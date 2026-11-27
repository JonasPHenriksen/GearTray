using System.Runtime.InteropServices;
using System.Text;

namespace GearTray.Util;

/// <summary>
/// One reading of the PC's load. GPU values are null without an NVIDIA graphics card, CpuTemp without the PawnIO
/// driver, Fps when the game's frames can't be counted; FpsLow is the 1% low frame rate.
/// </summary>
public sealed record PcStatsInfo(int Cpu, double RamUsedGb, double RamTotalGb, int? Gpu, int? GpuTemp, double? VramUsedGb, double? VramTotalGb,
    int? CpuTemp = null, int? Fps = null, int? FpsLow = null, int? FpsAvg = null)
{
    /// <summary>Load of the busiest logical processor (a game held back by one thread shows here, not in Cpu).</summary>
    public int? CpuCoreMax { get; init; }
    public double? GpuPowerW { get; init; }
    public int? GpuClockMhz { get; init; }
    public int? GpuMemClockMhz { get; init; }
    public int? GpuFan { get; init; }
    /// <summary>What holds the GPU's clock back right now: "power", "thermal", "idle", or null for nothing.</summary>
    public string? GpuLimit { get; init; }
}

/// <summary>The graphics card for the hardware list (NVIDIA only).</summary>
public sealed record GpuDescription(string Name, string? Driver, string? Vbios, int? PcieWidth, int? PcieMaxWidth);

/// <summary>
/// CPU load (GetSystemTimes, since the previous reading, and per logical processor through NtQuerySystemInformation),
/// memory (GlobalMemoryStatusEx) and, on NVIDIA cards, GPU load, temperature, video memory, power, clocks, fan and
/// clock limits through NVML, the library the NVIDIA driver installs (nvml.dll in System32). CPU temperature comes from
/// CpuTemperature (PawnIO). Every call here is a cheap query of a counter; nothing polls hardware buses.
/// Call from one thread at a time.
/// </summary>
public static unsafe class PcStats
{
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int infoClass, void* info, int length, out int returned);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    /// <summary>SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION (48 bytes on x64).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorTimes { public long Idle, Kernel, User, Dpc, Interrupt; public uint InterruptCount; }
    private const int SystemProcessorPerformanceInformation = 8;

    [StructLayout(LayoutKind.Sequential)] private struct NvUtilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct NvMemory { public ulong Total, Free, Used; }

    private const double GiB = 1024.0 * 1024 * 1024;
    private static long _idle, _kernel, _user;
    private static long[] _coreIdle = [], _coreTotal = [];
    private static bool _nvmlTried;
    private static IntPtr _nvml, _gpu;
    private static delegate* unmanaged[Cdecl]<IntPtr, NvUtilization*, int> _utilization;
    private static delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int> _temperature;
    private static delegate* unmanaged[Cdecl]<IntPtr, NvMemory*, int> _memory;
    // Optional (older drivers may lack them): power in mW, clock in MHz by type, fan in %, clock limit reasons.
    private static delegate* unmanaged[Cdecl]<IntPtr, uint*, int> _power, _fan;
    private static delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int> _clock;
    private static delegate* unmanaged[Cdecl]<IntPtr, ulong*, int> _reasons;

    public static PcStatsInfo Read()
    {
        int cpu = 0;
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long di = idle - _idle, total = kernel - _kernel + (user - _user); // kernel time includes idle time
            if (_kernel != 0 && total > 0) cpu = (int)Math.Round(100.0 * (total - di) / total);
            (_idle, _kernel, _user) = (idle, kernel, user);
        }
        int? coreMax = BusiestCore();

        var m = new MEMORYSTATUSEX { dwLength = (uint)sizeof(MEMORYSTATUSEX) };
        GlobalMemoryStatusEx(ref m);

        int? gpu = null, temp = null, clock = null, memClock = null, fan = null;
        double? vramUsed = null, vramTotal = null, power = null;
        string? limit = null;
        if (Nvml())
        {
            NvUtilization u;
            if (_utilization(_gpu, &u) == 0) gpu = (int)u.Gpu;
            uint t;
            if (_temperature(_gpu, 0 /* NVML_TEMPERATURE_GPU */, &t) == 0) temp = (int)t;
            NvMemory mem;
            if (_memory(_gpu, &mem) == 0) { vramUsed = mem.Used / GiB; vramTotal = mem.Total / GiB; }
            uint v;
            if (_power != null && _power(_gpu, &v) == 0) power = v / 1000.0;
            if (_clock != null && _clock(_gpu, 0 /* graphics */, &v) == 0) clock = (int)v;
            if (_clock != null && _clock(_gpu, 2 /* memory */, &v) == 0) memClock = (int)v;
            if (_fan != null && _fan(_gpu, &v) == 0) fan = (int)v;
            ulong r;
            if (_reasons != null && _reasons(_gpu, &r) == 0) limit = LimitName(r);
        }
        int? cpuTemp = CpuTemperature.Read() is double c ? (int)Math.Round(c) : null;
        return new PcStatsInfo(Math.Clamp(cpu, 0, 100), (m.ullTotalPhys - m.ullAvailPhys) / GiB, m.ullTotalPhys / GiB, gpu, temp, vramUsed, vramTotal, cpuTemp)
        {
            CpuCoreMax = coreMax, GpuPowerW = power, GpuClockMhz = clock, GpuMemClockMhz = memClock, GpuFan = fan, GpuLimit = limit,
        };
    }

    /// <summary>Diagnostics (--history-bench): the average time of each query, in ms, over n rounds.</summary>
    public static List<(string Name, double Ms)> Profile(int n)
    {
        var result = new List<(string, double)>();
        void Time(string name, Action a)
        {
            a();
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = 0; i < n; i++) a();
            result.Add((name, System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds / n));
        }
        Time("GetSystemTimes", () => GetSystemTimes(out _, out _, out _));
        Time("per-core times", () => BusiestCore());
        Time("memory", () => { var m = new MEMORYSTATUSEX { dwLength = (uint)sizeof(MEMORYSTATUSEX) }; GlobalMemoryStatusEx(ref m); });
        if (Nvml())
        {
            byte* s = (byte*)NativeMemory.AllocZeroed(64);
            Time("NVML load", () => _utilization(_gpu, (NvUtilization*)s));
            Time("NVML temperature", () => _temperature(_gpu, 0, (uint*)s));
            Time("NVML memory", () => _memory(_gpu, (NvMemory*)s));
            if (_power != null) Time("NVML power", () => _power(_gpu, (uint*)s));
            if (_clock != null) Time("NVML clocks (2)", () => { _clock(_gpu, 0, (uint*)s); _clock(_gpu, 2, (uint*)s); });
            if (_fan != null) Time("NVML fan", () => _fan(_gpu, (uint*)s));
            if (_reasons != null) Time("NVML clock limits", () => _reasons(_gpu, (ulong*)s));
            NativeMemory.Free(s);
        }
        Time("CPU temperature", () => CpuTemperature.Read());
        Time("network speed", () => NetworkSpeed.Read());
        return result;
    }

    /// <summary>NVML clock event reasons: thermal and hardware slowdowns first, then the power limit, then idle.</summary>
    private static string? LimitName(ulong r) =>
        (r & (0x8 | 0x20 | 0x40)) != 0 ? "thermal"   // HW slowdown, SW thermal, HW thermal
        : (r & (0x4 | 0x80)) != 0 ? "power"          // SW power cap, HW power brake
        : (r & 0x1) != 0 ? "idle"
        : null;

    /// <summary>Highest load of any logical processor since the previous reading.</summary>
    private static int? BusiestCore()
    {
        int n = Math.Min(Environment.ProcessorCount, 256);
        var times = stackalloc ProcessorTimes[n];
        if (NtQuerySystemInformation(SystemProcessorPerformanceInformation, times, n * sizeof(ProcessorTimes), out int got) != 0) return null;
        n = Math.Min(n, got / sizeof(ProcessorTimes));
        bool first = _coreIdle.Length != n;
        if (first) { _coreIdle = new long[n]; _coreTotal = new long[n]; }
        int max = 0;
        for (int i = 0; i < n; i++)
        {
            long total = times[i].Kernel + times[i].User; // kernel time includes idle time
            long dt = total - _coreTotal[i], di = times[i].Idle - _coreIdle[i];
            if (!first && dt > 0) max = Math.Max(max, (int)Math.Round(100.0 * (dt - di) / dt));
            _coreTotal[i] = total;
            _coreIdle[i] = times[i].Idle;
        }
        return first ? null : Math.Clamp(max, 0, 100);
    }

    /// <summary>The first NVIDIA GPU's name, driver, VBIOS and PCIe link width; null without NVML.</summary>
    public static GpuDescription? Describe()
    {
        if (!Nvml()) return null;
        string? Text(string export, bool perDevice)
        {
            if (!NativeLibrary.TryGetExport(_nvml, export, out var f)) return null;
            byte* buf = stackalloc byte[96];
            int rc = perDevice ? ((delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, int>)f)(_gpu, buf, 96)
                               : ((delegate* unmanaged[Cdecl]<byte*, uint, int>)f)(buf, 96);
            return rc == 0 ? Marshal.PtrToStringUTF8((IntPtr)buf) : null;
        }
        int? Number(string export)
        {
            if (!NativeLibrary.TryGetExport(_nvml, export, out var f)) return null;
            uint v;
            return ((delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)f)(_gpu, &v) == 0 ? (int)v : null;
        }
        return new GpuDescription(Text("nvmlDeviceGetName", true) ?? "NVIDIA GPU", Text("nvmlSystemGetDriverVersion", false),
            Text("nvmlDeviceGetVbiosVersion", true), Number("nvmlDeviceGetCurrPcieLinkWidth"), Number("nvmlDeviceGetMaxPcieLinkWidth"));
    }

    /// <summary>Loads NVML from its fixed install paths (never the search path) and picks the first GPU.</summary>
    private static bool Nvml()
    {
        if (_nvmlTried) return _gpu != IntPtr.Zero;
        _nvmlTried = true;
        string[] paths = [Path.Combine(Environment.SystemDirectory, "nvml.dll"), @"C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll"];
        foreach (var path in paths)
        {
            if (!File.Exists(path) || !NativeLibrary.TryLoad(path, out var lib)) continue;
            try
            {
                var init = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(lib, "nvmlInit_v2");
                if (init() != 0) { Log.Info("NVML didn't start; no GPU stats"); return false; }
                var byIndex = (delegate* unmanaged[Cdecl]<uint, IntPtr*, int>)NativeLibrary.GetExport(lib, "nvmlDeviceGetHandleByIndex_v2");
                IntPtr device;
                if (byIndex(0, &device) != 0 || device == IntPtr.Zero) return false;
                _utilization = (delegate* unmanaged[Cdecl]<IntPtr, NvUtilization*, int>)NativeLibrary.GetExport(lib, "nvmlDeviceGetUtilizationRates");
                _temperature = (delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int>)NativeLibrary.GetExport(lib, "nvmlDeviceGetTemperature");
                _memory = (delegate* unmanaged[Cdecl]<IntPtr, NvMemory*, int>)NativeLibrary.GetExport(lib, "nvmlDeviceGetMemoryInfo");
                if (NativeLibrary.TryGetExport(lib, "nvmlDeviceGetPowerUsage", out var p)) _power = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)p;
                if (NativeLibrary.TryGetExport(lib, "nvmlDeviceGetFanSpeed", out var f)) _fan = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)f;
                if (NativeLibrary.TryGetExport(lib, "nvmlDeviceGetClockInfo", out var c)) _clock = (delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int>)c;
                if (NativeLibrary.TryGetExport(lib, "nvmlDeviceGetCurrentClocksEventReasons", out var r)
                    || NativeLibrary.TryGetExport(lib, "nvmlDeviceGetCurrentClocksThrottleReasons", out r))
                    _reasons = (delegate* unmanaged[Cdecl]<IntPtr, ulong*, int>)r;
                _nvml = lib;
                _gpu = device;
                return true;
            }
            catch (EntryPointNotFoundException ex)
            {
                Log.Info("NVML is missing a function: " + ex.Message);
                return false;
            }
        }
        return false;
    }
}
