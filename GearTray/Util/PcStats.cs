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
/// What a graphics card can really report. Anything else is a driver answering with garbage (seen while it was being
/// updated), and is treated as no reading: when reading it, and when repairing history rows recorded before.
/// </summary>
public static class GpuSane
{
    public static bool Load(double v) => v is >= 0 and <= 100;
    public static bool Temp(double v) => v is > 0 and < 130;
    public static bool PowerW(double v) => v is >= 0 and < 2000;
    public static bool ClockMhz(double v) => v is >= 0 and < 50_000;
    public static bool Fan(double v) => v is >= 0 and <= 150; // NVML: "may exceed 100% on some boards"
    public static bool VramGb(double v) => v is >= 0 and <= 512;

    /// <summary>The check for a GPU column of the perf files, or null for a column that isn't the GPU's.</summary>
    public static Func<double, bool>? ForColumn(string column) => column switch
    {
        "gpu" or "gpu_max" => Load,
        "gpu_temp" or "gpu_temp_max" => Temp,
        "gpu_power_w" => PowerW,
        "gpu_clock_mhz" or "gpu_mem_clock_mhz" => ClockMhz,
        "gpu_fan" => Fan,
        "vram_gb" => VramGb,
        _ => null,
    };
}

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
    // NVML is set up on first use and again whenever it stops answering (a driver update replaces the library under
    // a running GearTray): tried at most once a minute while it isn't working. NvmlGate keeps the hardware list's
    // Describe (upkeep thread) from using the library while the sampler swaps it.
    private static readonly object NvmlGate = new();
    private static long _nvmlRetryAt;
    private static int _nvmlMisses;
    private static bool _nvmlDownLogged;
    private static IntPtr _nvml, _gpu;
    private static delegate* unmanaged[Cdecl]<int> _shutdown;
    private static delegate* unmanaged[Cdecl]<IntPtr, NvUtilization*, int> _utilization;
    private static delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int> _temperature;
    private static delegate* unmanaged[Cdecl]<IntPtr, NvMemory*, int> _memory;
    // Optional (older drivers may lack them): power in mW, clock in MHz by type, fan in %, clock limit reasons.
    private static delegate* unmanaged[Cdecl]<IntPtr, uint*, int> _power, _fan;
    private static delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int> _clock;
    private static delegate* unmanaged[Cdecl]<IntPtr, ulong*, int> _reasons;

    // The CPU times to measure the first reading against, so it isn't 0 % (it goes into the history's first minute).
    static PcStats() => GetSystemTimes(out _idle, out _kernel, out _user);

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
        lock (NvmlGate)
        {
            if (Nvml())
            {
                // A driver in the middle of an update can answer "success" with garbage (a load of 686 million %,
                // 8388369 °C): a value no GPU can have counts as no reading, so it never reaches the history.
                NvUtilization u;
                if (_utilization(_gpu, &u) == 0 && GpuSane.Load(u.Gpu)) gpu = (int)u.Gpu;
                uint t;
                if (_temperature(_gpu, 0 /* NVML_TEMPERATURE_GPU */, &t) == 0 && GpuSane.Temp(t)) temp = (int)t;
                NvMemory mem;
                if (_memory(_gpu, &mem) == 0 && GpuSane.VramGb(mem.Total / GiB) && mem.Used <= mem.Total) { vramUsed = mem.Used / GiB; vramTotal = mem.Total / GiB; }
                uint v;
                if (_power != null && _power(_gpu, &v) == 0 && GpuSane.PowerW(v / 1000.0)) power = v / 1000.0;
                if (_clock != null && _clock(_gpu, 0 /* graphics */, &v) == 0 && GpuSane.ClockMhz(v)) clock = (int)v;
                if (_clock != null && _clock(_gpu, 2 /* memory */, &v) == 0 && GpuSane.ClockMhz(v)) memClock = (int)v;
                if (_fan != null && _fan(_gpu, &v) == 0 && GpuSane.Fan(v)) fan = (int)v;
                ulong r;
                if (_reasons != null && _reasons(_gpu, &r) == 0) limit = LimitName(r);
                // Load and temperature both failing (or both garbage) for several readings in a row: the driver went
                // away under us (updated, reinstalled or crashed). Let go of the library so the next try loads the new one.
                if (gpu is null && temp is null)
                {
                    if (++_nvmlMisses >= 5) ResetNvml("the GPU stopped answering (driver update or crash?)");
                }
                else _nvmlMisses = 0;
            }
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
        lock (NvmlGate)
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

    /// <summary>Whether NVML has been set up and still answers (false: no NVIDIA GPU, or it's being set up again).</summary>
    public static bool GpuReadable { get { lock (NvmlGate) return Nvml(); } }

    /// <summary>The first NVIDIA GPU's name, driver, VBIOS and PCIe link width; null without NVML.</summary>
    public static GpuDescription? Describe()
    {
        lock (NvmlGate) return DescribeLocked();
    }

    private static GpuDescription? DescribeLocked()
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

    /// <summary>The graphics card's power limit now, as it comes, and the lowest and highest it can be set to, in W; null when it doesn't say. Only read.</summary>
    public static (double Now, double Default, double Min, double Max)? GpuPowerLimits()
    {
        lock (NvmlGate)
        {
            if (!Nvml()) return null;
            uint now, normal, min, max;
            if (!NativeLibrary.TryGetExport(_nvml, "nvmlDeviceGetPowerManagementLimit", out var a) || ((delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)a)(_gpu, &now) != 0
                || !NativeLibrary.TryGetExport(_nvml, "nvmlDeviceGetPowerManagementDefaultLimit", out var b) || ((delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)b)(_gpu, &normal) != 0
                || !NativeLibrary.TryGetExport(_nvml, "nvmlDeviceGetPowerManagementLimitConstraints", out var c) || ((delegate* unmanaged[Cdecl]<IntPtr, uint*, uint*, int>)c)(_gpu, &min, &max) != 0) return null;
            return new[] { now, normal, min, max }.All(v => GpuSane.PowerW(v / 1000.0)) ? (now / 1000.0, normal / 1000.0, min / 1000.0, max / 1000.0) : null;
        }
    }

    /// <summary>Diagnostics (--recovery-test): let go of NVML as after a driver update.</summary>
    public static void SimulateGpuLoss() { lock (NvmlGate) ResetNvml("test"); }

    /// <summary>Diagnostics: skip the wait before NVML is tried again.</summary>
    public static void RetryNowForTest() { lock (NvmlGate) _nvmlRetryAt = 0; }

    /// <summary>Lets go of NVML (call with NvmlGate held); the next reading tries to set it up again in a few seconds.</summary>
    private static void ResetNvml(string why)
    {
        Log.Warn($"GPU stats: {why}; setting NVML up again");
        try { if (_shutdown != null) _shutdown(); } catch (Exception) { }
        if (_nvml != IntPtr.Zero) NativeLibrary.Free(_nvml);
        _nvml = _gpu = IntPtr.Zero;
        _shutdown = null;
        _utilization = null; _temperature = null; _memory = null; _power = null; _fan = null; _clock = null; _reasons = null;
        _nvmlMisses = 0;
        _nvmlDownLogged = false;
        _nvmlRetryAt = Environment.TickCount64 + 10_000; // give a driver install a moment
    }

    /// <summary>
    /// Loads NVML from its fixed install paths (never the search path) and picks the first GPU. While that fails it's
    /// tried again at most once a minute (cheap: a file check, and nvmlInit only when the library is there).
    /// Call with NvmlGate held.
    /// </summary>
    private static bool Nvml()
    {
        if (_gpu != IntPtr.Zero) return true;
        long now = Environment.TickCount64;
        if (now < _nvmlRetryAt) return false;
        _nvmlRetryAt = now + 60_000;
        bool ok = LoadNvml(out string? why);
        if (ok)
        {
            if (_nvmlDownLogged) Log.Info("GPU stats: NVML answers again");
            _nvmlDownLogged = false;
        }
        else if (!_nvmlDownLogged)
        {
            _nvmlDownLogged = true;
            Log.Info($"GPU stats unavailable: {why ?? "no NVIDIA driver found"}; trying again every minute");
        }
        return ok;
    }

    private static bool LoadNvml(out string? why)
    {
        why = null;
        string[] paths = [Path.Combine(Environment.SystemDirectory, "nvml.dll"), @"C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll"];
        foreach (var path in paths)
        {
            if (!File.Exists(path) || !NativeLibrary.TryLoad(path, out var lib)) continue;
            try
            {
                // Every required function is looked up before nvmlInit, so a missing one never frees an initialised library.
                var init = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(lib, "nvmlInit_v2");
                var shutdown = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(lib, "nvmlShutdown");
                var byIndex = (delegate* unmanaged[Cdecl]<uint, IntPtr*, int>)NativeLibrary.GetExport(lib, "nvmlDeviceGetHandleByIndex_v2");
                var utilization = (delegate* unmanaged[Cdecl]<IntPtr, NvUtilization*, int>)NativeLibrary.GetExport(lib, "nvmlDeviceGetUtilizationRates");
                var temperature = (delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int>)NativeLibrary.GetExport(lib, "nvmlDeviceGetTemperature");
                var memory = (delegate* unmanaged[Cdecl]<IntPtr, NvMemory*, int>)NativeLibrary.GetExport(lib, "nvmlDeviceGetMemoryInfo");
                int rc = init();
                if (rc != 0) { why = $"NVML didn't start ({rc})"; NativeLibrary.Free(lib); return false; }
                IntPtr device;
                if (byIndex(0, &device) != 0 || device == IntPtr.Zero)
                {
                    why = "NVML found no GPU";
                    shutdown();
                    NativeLibrary.Free(lib);
                    return false;
                }
                _shutdown = shutdown;
                _utilization = utilization;
                _temperature = temperature;
                _memory = memory;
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
                why = "NVML is missing a function: " + ex.Message;
                NativeLibrary.Free(lib);
                return false;
            }
        }
        return false;
    }
}
