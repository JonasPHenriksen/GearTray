using System.Diagnostics;
using System.Runtime.InteropServices;
using GearTray.Input;

namespace GearTray.Util;

/// <summary>
/// Every running program's CPU time and memory at one moment, from one NtQuerySystemInformation call (what Task
/// Manager reads): program names only (MsMpEng.exe), never paths, command lines or window titles. About a millisecond.
/// </summary>
public sealed unsafe class ProcessSnapshot
{
    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int infoClass, void* info, int length, out int returned);
    private const int SystemProcessInformation = 5;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    private static readonly object BufferGate = new();
    private static void* _buffer;
    private static int _bufferSize;

    /// <summary>When it was taken (Stopwatch ticks).</summary>
    public long Stamp { get; private init; }
    /// <summary>
    /// Per process (id and start time, so a reused id is another process): its name, CPU time (100 ns) and memory
    /// (private working set in bytes: Task Manager's Memory column).
    /// </summary>
    public Dictionary<(uint Pid, long Created), (string Name, long Cpu, long Memory)> Processes { get; private init; } = [];

    /// <summary>Takes a snapshot; names are reused from the previous one, so a minute's snapshot makes few new strings.</summary>
    public static ProcessSnapshot Take(ProcessSnapshot? previous = null)
    {
        var list = new Dictionary<(uint, long), (string, long, long)>(previous?.Processes.Count ?? 400);
        lock (BufferGate)
        {
            if (_buffer == null) { _bufferSize = 1 << 20; _buffer = NativeMemory.Alloc((nuint)_bufferSize); }
            int status, returned;
            while ((status = NtQuerySystemInformation(SystemProcessInformation, _buffer, _bufferSize, out returned)) == StatusInfoLengthMismatch)
            {
                NativeMemory.Free(_buffer);
                _bufferSize = Math.Max(_bufferSize * 2, returned + 65536);
                _buffer = NativeMemory.Alloc((nuint)_bufferSize);
            }
            long stamp = Stopwatch.GetTimestamp();
            if (status < 0) return new ProcessSnapshot { Stamp = stamp, Processes = list };
            // SYSTEM_PROCESS_INFORMATION (x64): NextEntryOffset 0, WorkingSetPrivateSize 8, CreateTime 32, UserTime 40,
            // KernelTime 48, ImageName (UNICODE_STRING: Length 56, Buffer 64), UniqueProcessId 80.
            byte* p = (byte*)_buffer;
            while (true)
            {
                uint next = *(uint*)p;
                uint pid = (uint)*(ulong*)(p + 80);
                if (pid != 0) // 0 is the idle "process": its time is the CPU doing nothing
                {
                    long created = *(long*)(p + 32);
                    long cpu = *(long*)(p + 40) + *(long*)(p + 48);
                    string name;
                    if (previous is not null && previous.Processes.TryGetValue((pid, created), out var known)) name = known.Name;
                    else
                    {
                        ushort bytes = *(ushort*)(p + 56);
                        char* chars = *(char**)(p + 64);
                        name = bytes > 0 && chars != null ? new string(chars, 0, bytes / 2) : pid == 4 ? "System" : $"process {pid}";
                    }
                    list[(pid, created)] = (name, cpu, *(long*)(p + 8));
                }
                if (next == 0) break;
                p += next;
            }
            return new ProcessSnapshot { Stamp = stamp, Processes = list };
        }
    }

    /// <summary>
    /// The CPU time each program used between from and this snapshot (100 ns, several processes of one program added
    /// up), and the wall time between them. A program that started in between counts all its time; one that ended in
    /// between can't be seen.
    /// </summary>
    public (Dictionary<string, long> ByName, long GameCpu, long WallTicks) Since(ProcessSnapshot from, uint gamePid = 0)
    {
        var byName = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long game = 0;
        foreach (var (key, (name, cpu, _)) in Processes)
        {
            long used = from.Processes.TryGetValue(key, out var before) ? cpu - before.Cpu : cpu;
            if (used <= 0) continue;
            if (gamePid != 0 && key.Pid == gamePid) { game += used; continue; }
            byName[name] = byName.GetValueOrDefault(name) + used;
        }
        long wall = (long)((Stamp - from.Stamp) * (1e7 / Stopwatch.Frequency));
        return (byName, game, wall);
    }

    /// <summary>The programs holding the most memory (several processes of one program added up), most first.</summary>
    public List<(string Name, long Bytes)> TopMemory(int count) =>
        Processes.Values.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, g.Sum(p => p.Memory))).OrderByDescending(x => x.Item2).Take(count).ToList();
}

/// <summary>
/// The GPU use of each program, from Windows' "GPU Engine" counters (what Task Manager's GPU column shows): two
/// readings a second apart. Tens of milliseconds of CPU, so only used while the GPU is busy without a game.
/// </summary>
public static unsafe class GpuPrograms
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, void* items);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
    private const uint FmtDouble = 0x200, FmtNoCap100 = 0x8000, MoreData = 0x800007D2;

    /// <summary>Program name → GPU % (its busiest engine, as Task Manager counts it), busiest first; empty if unreadable.</summary>
    public static List<(string Name, double Percent)> Sample(int intervalMs = 1000)
    {
        var result = new List<(string, double)>();
        if (PdhOpenQueryW(null, IntPtr.Zero, out var query) != 0) return result;
        try
        {
            if (PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out var counter) != 0) return result;
            PdhCollectQueryData(query);
            Thread.Sleep(intervalMs);
            if (PdhCollectQueryData(query) != 0) return result;
            uint size = 0;
            if (PdhGetFormattedCounterArrayW(counter, FmtDouble | FmtNoCap100, ref size, out uint count, null) != MoreData || size == 0) return result;
            void* items = NativeMemory.Alloc(size);
            try
            {
                if (PdhGetFormattedCounterArrayW(counter, FmtDouble | FmtNoCap100, ref size, out count, items) != 0) return result;
                // PDH_FMT_COUNTERVALUE_ITEM_W (x64): name pointer 0, CStatus 8, double 16; 24 bytes each.
                // Instance names: "pid_1234_luid_0x…_phys_0_eng_3_engtype_3D".
                var perEngine = new Dictionary<(uint Pid, string Engine), double>();
                for (uint i = 0; i < count; i++)
                {
                    byte* item = (byte*)items + i * 24;
                    if (*(uint*)(item + 8) > 1) continue; // not valid data (an instance that came or went)
                    string name = new((char*)*(IntPtr*)item);
                    double value = *(double*)(item + 16);
                    if (value <= 0 || !name.StartsWith("pid_", StringComparison.Ordinal)) continue;
                    int end = name.IndexOf('_', 4), type = name.LastIndexOf("engtype_", StringComparison.Ordinal);
                    if (end < 0 || type < 0 || !uint.TryParse(name.AsSpan(4, end - 4), out uint pid)) continue;
                    var key = (pid, name[(type + 8)..]);
                    perEngine[key] = perEngine.GetValueOrDefault(key) + value;
                }
                var names = ProcessSnapshot.Take().Processes.GroupBy(kv => kv.Key.Pid).ToDictionary(g => g.Key, g => g.First().Value.Name);
                foreach (var g in perEngine.GroupBy(kv => kv.Key.Pid).Select(g => (Pid: g.Key, Percent: g.Max(kv => kv.Value)))
                             .GroupBy(x => names.GetValueOrDefault(x.Pid) ?? $"process {x.Pid}", StringComparer.OrdinalIgnoreCase))
                    result.Add((g.Key, Math.Min(100, g.Sum(x => x.Percent))));
            }
            finally { NativeMemory.Free(items); }
        }
        finally { PdhCloseQuery(query); }
        return result.OrderByDescending(r => r.Item2).ToList();
    }
}

/// <summary>
/// "What was busy": when the PC is busy without a game (CPU or GPU on average over DesktopCpu/DesktopGpu % for two
/// minutes or more in a row) or a game stutters (HitchesPerWindow or more frames over 50 ms within 10 seconds), it
/// writes one "busy" event for the whole stretch with the three busiest programs by name and their share of the CPU
/// (and of the GPU when that was the busy part). Memory nearly full (FullRam % for MinFull or longer) is one event
/// too, with the three programs holding the most at its peak; so are uploading without a game (UploadMbs for MinUpload)
/// and running hot (HotCpu / HotGpu °C for HotSeconds). The alert callback hears, once per stretch, the ones worth a
/// notification while they last: the GPU or CPU busy for long, memory full, an upload, heat. Nothing is written while the PC is quiet. The cost is one process
/// snapshot a minute on the desktop and one every 10 seconds in a game that FPS can be counted for (about a
/// millisecond each), plus a one-second GPU reading per minute only while the GPU is busy without a game.
/// Fed from the sampler's thread once a second; Finish (any thread) closes what's open.
/// </summary>
public sealed class BusyWatch
{
    public const double DesktopCpu = 20, DesktopGpu = 30;
    public const int HitchesPerWindow = 3, GameWindowSeconds = 10, MaxGameEvents = 20;

    private readonly Action<DateTime, string> _write;
    private readonly Func<int?> _hitches;
    private readonly Func<List<(string Name, double Percent)>> _gpuSample;
    private readonly object _gate = new();

    // The window being measured: a calendar minute on the desktop, 10 seconds in a game.
    private bool? _inGame;
    private GameSession? _game;
    private DateTime _windowStart, _lastSample;
    private double _cpuSum, _gpuSum;
    private int _samples;
    private int? _hitchesAtStart;
    private ProcessSnapshot? _at;

    // The busy stretch so far (null: none open).
    private Stretch? _stretch;
    private int _gameEvents;

    // Memory nearly full: RAM in use on average over a window at or above FullRam %, for MinFull or longer. It carries
    // on across a game starting or ending (only sleep or stopping ends it) and names the programs at its peak.
    public const double FullRam = 90;
    public static readonly TimeSpan MinFull = TimeSpan.FromMinutes(2);
    private double _ramSum, _ramTotal;
    private MemoryStretch? _memory;

    private sealed class MemoryStretch
    {
        public DateTime From, To;
        public bool Alerted;
        public double Peak, TotalGb;
        public List<(string Name, long Bytes)> Top = [];
    }

    private sealed class Stretch
    {
        public DateTime From, To;
        public int Windows, Hitches, CpuWindows, GpuWindows;
        public double CpuSum, GpuSum;
        public long Wall, Game;
        public readonly Dictionary<string, long> Cpu = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, double> Gpu = new(StringComparer.OrdinalIgnoreCase);
        public bool GpuReading, CpuAlerted, GpuAlerted;
    }

    // Uploading without a game: UploadMbs MB/s or more on average over desktop minutes, for MinUpload or longer. Which
    // program sends can't be told cheaply; the busiest on the CPU meanwhile is a hint.
    public const double UploadMbs = 1;
    public static readonly TimeSpan MinUpload = TimeSpan.FromMinutes(10);
    private double _upSum;
    private int _upSamples;
    private UploadStretch? _upload;

    private sealed class UploadStretch
    {
        public DateTime From, To;
        public double Mb, Peak;
        public long Wall;
        public bool Alerted;
        public readonly Dictionary<string, long> Cpu = new(StringComparer.OrdinalIgnoreCase);
    }

    // Running hot: the CPU at HotCpu °C or the GPU at HotGpu °C or more for HotSeconds (dips of a degree or two don't
    // end it), in games too. One event when it ends, and a notification when it reaches HotSeconds.
    public const int HotCpu = 95, HotGpu = 85, HotSeconds = 120;
    private readonly Heat _cpuHeat = new("CPU", HotCpu), _gpuHeat = new("GPU", HotGpu);

    private sealed class Heat(string part, int limit)
    {
        public readonly string Part = part;
        public readonly int Limit = limit;
        public bool Open, Alerted;
        public DateTime From, Last;
        public int Seconds, Max;
        public string? Game;
    }

    /// <summary>Long stretches that are expected (Defender scanning, Windows installing updates, the search index): no notification.</summary>
    private static readonly HashSet<string> Maintenance = new(StringComparer.OrdinalIgnoreCase)
    {
        "MsMpEng.exe", "MpDefenderCoreService.exe", "NisSrv.exe", "TiWorker.exe", "TrustedInstaller.exe", "MoUsoCoreWorker.exe",
        "wuauclt.exe", "SearchIndexer.exe", "SearchProtocolHost.exe",
    };

    /// <summary>A notification is due after this much: the GPU or the CPU busy without a game.</summary>
    public const int GpuAlertMinutes = 10, CpuAlertMinutes = 30;

    private readonly Action<string, string, string>? _alert;

    /// <param name="write">Writes a "busy" event (its time, its text).</param>
    /// <param name="hitches">The running game's frames over 50 ms so far, or null when they can't be counted.</param>
    /// <param name="gpuSample">Per-program GPU use (slow: called on a pool thread).</param>
    /// <param name="alert">Something worth a notification right now (category "busy" or "hot", title, text).</param>
    public BusyWatch(Action<DateTime, string> write, Func<int?> hitches, Func<List<(string Name, double Percent)>>? gpuSample = null,
        Action<string, string, string>? alert = null)
    {
        _write = write;
        _hitches = hitches;
        _gpuSample = gpuSample ?? (() => GpuPrograms.Sample());
        _alert = alert;
    }

    /// <summary>Snapshots taken so far (for the cost measurement).</summary>
    public int Snapshots { get; private set; }

    public void OnSample(PcSample s)
    {
        lock (_gate)
        {
            bool inGame = s.Game is not null;
            bool gap = _lastSample != default && (s.Time - _lastSample > TimeSpan.FromSeconds(90) || s.Time < _lastSample);
            if (_inGame != inGame || (inGame && s.Game!.Pid != _game?.Pid) || gap)
            {
                // Desktop ↔ game, another game, or the PC slept: close what's open and start measuring afresh.
                CloseStretch();
                CloseUpload();
                if (gap) { CloseMemory(); CloseHeat(_cpuHeat); CloseHeat(_gpuHeat); }
                if (inGame && s.Game!.Pid != _game?.Pid) _gameEvents = 0;
                _inGame = inGame;
                _game = s.Game;
                StartWindow(s.Time, Snapshot());
            }
            else if (inGame ? s.Time - _windowStart >= TimeSpan.FromSeconds(GameWindowSeconds) : Minute(s.Time) != _windowStart)
            {
                var now = Snapshot();
                EndWindow(now, s.Time);
                StartWindow(s.Time, now);
            }
            _lastSample = s.Time;
            if (s.Stats is { } st)
            {
                _cpuSum += st.Cpu;
                _gpuSum += st.Gpu ?? 0;
                if (st.RamTotalGb > 0) { _ramSum += 100 * st.RamUsedGb / st.RamTotalGb; _ramTotal = st.RamTotalGb; }
                _samples++;
                HeatSample(_cpuHeat, st.CpuTemp, s);
                HeatSample(_gpuHeat, st.GpuTemp, s);
            }
            if (s.Up is double up && !inGame) { _upSum += up; _upSamples++; }
        }
    }

    private void HeatSample(Heat h, int? temp, PcSample s)
    {
        if (temp is not int c) return;
        if (c >= h.Limit)
        {
            if (!h.Open) { h.Open = true; h.Alerted = false; h.From = s.Time; h.Seconds = 0; h.Max = 0; h.Game = s.Game?.Name; }
            h.Seconds++;
            h.Last = s.Time;
            h.Max = Math.Max(h.Max, c);
            if (!h.Alerted && h.Seconds >= HotSeconds)
            {
                h.Alerted = true;
                _alert?.Invoke("hot", $"{h.Part} running hot",
                    $"The {h.Part} has been at {h.Limit} °C or more for 2 minutes (now {c} °C){(h.Game is string g ? $", in {g}" : "")}. Check its cooling.");
            }
        }
        else if (h.Open && c < h.Limit - 2) CloseHeat(h);
    }

    private void CloseHeat(Heat h)
    {
        if (!h.Open) return;
        h.Open = false;
        if (h.Seconds < HotSeconds) return;
        _write(h.From, $"{h.Part} at {h.Limit} °C or more for {History.Duration(h.Last - h.From + TimeSpan.FromSeconds(1))} (up to {h.Max} °C)" +
                       (h.Game is string g ? $", in {g}" : ""));
    }

    private void CloseUpload()
    {
        var u = _upload;
        _upload = null;
        if (u is null || u.To - u.From < MinUpload) return;
        var top = TopCpu(u.Cpu, u.Wall, 2);
        _write(u.From, $"Uploading without a game for {History.Duration(u.To - u.From)} ({u.Mb / 1000:0.0} GB sent, up to {u.Peak:0.0} MB/s)" +
                       (top.Count > 0 ? ". Busiest on the CPU meanwhile: " + string.Join(", ", top) : ""));
    }

    private static string Pct(double v) => v >= 10 ? $"{v:0}%" : $"{v:0.#}%";

    /// <summary>The busiest programs of a stretch as "name 12%" (share of the whole CPU), those under 0.5% left out.</summary>
    private static List<string> TopCpu(Dictionary<string, long> cpu, long wall, int count)
    {
        if (wall <= 0) return [];
        double whole = wall * (double)Environment.ProcessorCount;
        return cpu.Where(kv => kv.Value / whole * 100 >= 0.5).OrderByDescending(kv => kv.Value).Take(count)
            .Select(kv => $"{kv.Key} {Pct(kv.Value / whole * 100)}").ToList();
    }

    /// <summary>GearTray stops or recording is switched off: write a busy stretch that is still open.</summary>
    public void Finish()
    {
        lock (_gate)
        {
            if (_at is not null && _samples > 0 && _inGame is not null)
            {
                var now = Snapshot();
                EndWindow(now, _lastSample, final: true);
            }
            CloseStretch();
            CloseMemory();
            CloseUpload();
            CloseHeat(_cpuHeat);
            CloseHeat(_gpuHeat);
            _inGame = null;
            _game = null;
            _at = null;
            _lastSample = default;
        }
    }

    private ProcessSnapshot Snapshot()
    {
        Snapshots++;
        return ProcessSnapshot.Take(_at);
    }

    private static DateTime Minute(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, t.Kind);

    private void StartWindow(DateTime t, ProcessSnapshot snap)
    {
        _windowStart = _inGame == true ? t : Minute(t);
        _cpuSum = _gpuSum = _ramSum = _upSum = 0;
        _samples = _upSamples = 0;
        _hitchesAtStart = _inGame == true ? _hitches() : null;
        _at = snap;
    }

    private void EndWindow(ProcessSnapshot now, DateTime end, bool final = false)
    {
        if (_at is null) return;
        double cpu = _samples > 0 ? _cpuSum / _samples : 0, gpu = _samples > 0 ? _gpuSum / _samples : 0;
        double ram = _samples > 0 ? _ramSum / _samples : 0;
        (Dictionary<string, long> ByName, long Game, long Wall)? since = null;
        (Dictionary<string, long> ByName, long Game, long Wall) Since() => since ??= now.Since(_at, _inGame == true ? _game!.Pid : 0);
        if (ram >= FullRam)
        {
            var m = _memory ??= new MemoryStretch { From = _windowStart };
            m.To = end;
            if (ram > m.Peak) { m.Peak = ram; m.TotalGb = _ramTotal; m.Top = now.TopMemory(3); }
            if (!m.Alerted && m.To - m.From >= MinFull)
            {
                m.Alerted = true;
                _alert?.Invoke("busy", "Memory nearly full", $"The memory has been {m.Peak:0}% full for {History.Duration(m.To - m.From)}. Most memory: " +
                                                             string.Join(", ", m.Top.Select(t => $"{t.Name} {t.Bytes / (double)(1L << 30):0.0} GB")));
            }
        }
        else if (!final) CloseMemory();

        // Uploading without a game (desktop minutes only: in a game it's the game's own traffic).
        double up = _upSamples > 0 ? _upSum / _upSamples : 0;
        if (_inGame != true && _upSamples >= (final ? 1 : 20) && up >= UploadMbs)
        {
            var u = _upload ??= new UploadStretch { From = _windowStart };
            u.To = end;
            u.Mb += _upSum;
            u.Peak = Math.Max(u.Peak, up);
            var (upCpu, _, upWall) = Since();
            u.Wall += upWall;
            foreach (var (name, ticks) in upCpu) u.Cpu[name] = u.Cpu.GetValueOrDefault(name) + ticks;
            if (!u.Alerted && u.To - u.From >= MinUpload)
            {
                u.Alerted = true;
                var top = TopCpu(u.Cpu, u.Wall, 2);
                _alert?.Invoke("busy", "Uploading without a game",
                    $"The PC has sent {u.Mb / 1000:0.0} GB in {History.Duration(u.To - u.From)} with no game running. Which program can't be told" +
                    (top.Count > 0 ? $"; the busiest on the CPU meanwhile: {string.Join(", ", top)}." : "."));
            }
        }
        else if (!final) CloseUpload();

        int hitches = 0;
        bool busy;
        if (_inGame == true)
        {
            hitches = _hitches() is int h && _hitchesAtStart is int h0 ? h - h0 : 0;
            busy = hitches >= HitchesPerWindow;
        }
        else busy = _samples >= (final ? 1 : 20) && (cpu >= DesktopCpu || gpu >= DesktopGpu);
        if (!busy)
        {
            if (!final) CloseStretch();
            return;
        }
        var st = _stretch ??= new Stretch { From = _windowStart };
        st.To = end;
        st.Windows++;
        st.Hitches += hitches;
        st.CpuSum += cpu;
        st.GpuSum += gpu;
        var (byName, game, wall) = Since();
        st.Wall += wall;
        st.Game += game;
        foreach (var (name, ticks) in byName) st.Cpu[name] = st.Cpu.GetValueOrDefault(name) + ticks;
        if (_inGame != true)
        {
            if (cpu >= DesktopCpu) st.CpuWindows++;
            if (gpu >= DesktopGpu) st.GpuWindows++;
            string length = History.Duration(st.To - st.From);
            if (!st.GpuAlerted && st.GpuWindows >= GpuAlertMinutes)
            {
                st.GpuAlerted = true;
                var gpuTop = st.Gpu.Where(kv => kv.Value >= 1).OrderByDescending(kv => kv.Value).Take(2).Select(kv => $"{kv.Key} {Pct(kv.Value)}").ToList();
                _alert?.Invoke("busy", "GPU busy without a game",
                    $"The GPU has been at {st.GpuSum / st.Windows:0}% for {length} with no game running" +
                    (gpuTop.Count > 0 ? $". On the GPU: {string.Join(", ", gpuTop)}." : $". Busiest on the CPU: {string.Join(", ", TopCpu(st.Cpu, st.Wall, 2))}."));
            }
            if (!st.CpuAlerted && st.CpuWindows >= CpuAlertMinutes)
            {
                st.CpuAlerted = true;
                var busiest = st.Cpu.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
                if (busiest is null || !Maintenance.Contains(busiest))
                    _alert?.Invoke("busy", "CPU busy without a game",
                        $"The CPU has been at {st.CpuSum / st.Windows:0}% for {length} with no game running. Busiest: {string.Join(", ", TopCpu(st.Cpu, st.Wall, 3))}.");
            }
        }
        if (_inGame != true && gpu >= DesktopGpu && !st.GpuReading)
        {
            // Which program uses the GPU takes a second to measure: on a pool thread, added to this stretch if it's still open.
            st.GpuReading = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<(string Name, double Percent)> found;
                try { found = _gpuSample(); }
                catch (Exception ex) { Log.Warn("GPU use per program: " + ex.Message); found = []; }
                lock (_gate)
                {
                    foreach (var (name, pct) in found) st.Gpu[name] = Math.Max(st.Gpu.GetValueOrDefault(name), pct);
                    st.GpuReading = false;
                }
            });
        }
    }

    private void CloseMemory()
    {
        var m = _memory;
        _memory = null;
        if (m is null || m.To - m.From < MinFull) return;
        string top = string.Join(", ", m.Top.Select(t => $"{t.Name} {t.Bytes / (double)(1L << 30):0.0} GB"));
        _write(m.From, $"Memory nearly full for {History.Duration(m.To - m.From)} (up to {m.Peak:0}% of {m.TotalGb:0} GB). " +
                       (top.Length > 0 ? "Most memory: " + top : "No program list"));
    }

    private void CloseStretch()
    {
        var st = _stretch;
        _stretch = null;
        if (st is null || st.Wall <= 0) return;
        bool game = _inGame == true;
        if (!game && st.Windows < 2) return; // a single busy minute: starting a program, say
        if (game && ++_gameEvents > MaxGameEvents) return;
        double whole = st.Wall * (double)Environment.ProcessorCount; // all the CPU time there was
        var top = TopCpu(st.Cpu, st.Wall, 3);
        string text;
        if (!game)
        {
            string length = History.Duration(st.To - st.From);
            text = $"Busy without a game for {length} (CPU {st.CpuSum / st.Windows:0}%, GPU {st.GpuSum / st.Windows:0}%). " +
                   (top.Count > 0 ? "Busiest: " + string.Join(", ", top) : "No single program stood out");
            var gpuTop = st.Gpu.Where(kv => kv.Value >= 1).OrderByDescending(kv => kv.Value).Take(3).Select(kv => $"{kv.Key} {Pct(kv.Value)}").ToList();
            if (gpuTop.Count > 0) text += ". On the GPU: " + string.Join(", ", gpuTop);
        }
        else
        {
            double others = st.Cpu.Values.Sum() / whole * 100, gameShare = st.Game / whole * 100;
            int secs = (int)Math.Round((st.To - st.From).TotalSeconds);
            string within = secs < 120 ? $"{secs} s" : History.Duration(st.To - st.From);
            text = $"{_game!.Name} stuttered: {st.Hitches} frames over 50 ms in {within}. " +
                   (top.Count > 0 ? $"Busy besides the game: {string.Join(", ", top)} (all others together {Pct(others)})"
                                  : $"Nothing else was busy (all others together {Pct(others)})") +
                   $"; the game itself {Pct(gameShare)}";
        }
        _write(st.From, text);
    }

    private static readonly System.Text.RegularExpressions.Regex DesktopText = new(
        @"^Busy without a game for (?<len>.+?) \(CPU (?<cpu>\d+)%, GPU (?<gpu>\d+)%\)\. (?:Busiest: (?<top>.+?)|No single program stood out)(?:\. On the GPU: (?<gtop>.+))?$");
    private static readonly System.Text.RegularExpressions.Regex GameText = new(
        @"^(?<game>.+) stuttered: (?<n>\d+) frames over 50 ms in (?<len>.+?)\. (?:Busy besides the game: (?<top>.+) \(all others together (?<others>[\d.]+%)\)" +
        @"|Nothing else was busy \(all others together (?<others>[\d.]+%)\)); the game itself (?<self>[\d.]+%)$");
    private static readonly System.Text.RegularExpressions.Regex UploadText = new(
        @"^Uploading without a game for (?<len>.+?) \((?<gb>[\d.]+) GB sent, up to (?<peak>[\d.]+) MB/s\)(?:\. Busiest on the CPU meanwhile: (?<top>.+))?$");
    private static readonly System.Text.RegularExpressions.Regex HeatText = new(
        @"^(?<part>CPU|GPU) at (?<lim>\d+) °C or more for (?<len>.+?) \(up to (?<max>\d+) °C\)(?:, in (?<game>.+))?$");
    private static readonly System.Text.RegularExpressions.Regex MemoryText = new(
        @"^Memory nearly full for (?<len>.+?) \(up to (?<pct>\d+)% of (?<total>\d+) GB\)\. (?:Most memory: (?<top>.+)|No program list)$");
    private static readonly System.Text.RegularExpressions.Regex ScanText = new(
        @"^Defender's (?<scan>.+?) (?<how>ran for|was stopped after) (?<len>.+?)(?:, (?<why>.+))?$");

    /// <summary>A busy or background event's text as two short table cells: what happened, and the busiest programs (or why).</summary>
    public static (string What, string Busiest) Columns(string text)
    {
        if (DesktopText.Match(text) is { Success: true } d)
        {
            int gpu = int.Parse(d.Groups["gpu"].Value);
            string what = $"No game: {d.Groups["len"].Value}, CPU {d.Groups["cpu"].Value}%" + (gpu >= DesktopGpu ? $", GPU {gpu}%" : "");
            string top = d.Groups["top"].Success ? d.Groups["top"].Value : "no single program";
            if (d.Groups["gtop"].Success) top += "; GPU: " + d.Groups["gtop"].Value;
            return (what, top);
        }
        if (GameText.Match(text) is { Success: true } g)
        {
            string what = $"{g.Groups["n"].Value} hitches in {g.Groups["len"].Value}: {g.Groups["game"].Value}";
            string top = $"game {g.Groups["self"].Value}; " +
                         (g.Groups["top"].Success ? $"{g.Groups["top"].Value}" : $"nothing else ({g.Groups["others"].Value})");
            return (what, top);
        }
        if (UploadText.Match(text) is { Success: true } upl)
            return ($"Upload: {upl.Groups["len"].Value}, {upl.Groups["gb"].Value} GB", upl.Groups["top"].Success ? "CPU meanwhile: " + upl.Groups["top"].Value : "");
        if (HeatText.Match(text) is { Success: true } hot)
            return ($"{hot.Groups["part"].Value} hot: {hot.Groups["len"].Value}, up to {hot.Groups["max"].Value} °C", hot.Groups["game"].Success ? hot.Groups["game"].Value : "");
        if (MemoryText.Match(text) is { Success: true } mem)
            return ($"Memory full: {mem.Groups["len"].Value}, up to {mem.Groups["pct"].Value}%", mem.Groups["top"].Success ? mem.Groups["top"].Value : "");
        if (ScanText.Match(text) is { Success: true } s)
        {
            string stopped = s.Groups["how"].Value == "ran for" ? "" : " (stopped)";
            return ($"Defender's {s.Groups["scan"].Value}: {s.Groups["len"].Value}{stopped}", s.Groups["why"].Success ? s.Groups["why"].Value : "");
        }
        return (text, "");
    }
}
