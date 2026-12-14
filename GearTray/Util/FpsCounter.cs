using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GearTray.Util;

/// <summary>
/// Frames per second of one process, counted from Windows' own graphics events (ETW): DXGI and Direct3D 9 present
/// calls, the way PresentMon counts them. Covers DirectX 9–12 games. OpenGL and Vulkan games don't call those, so
/// when the watched game has shown no DirectX present for a few seconds, the graphics kernel's (DxgKrnl) present
/// events are added, filtered to the one event counted, and taken away again for the next game; a DirectX game never
/// turns them on. Needs admin rights (GearTray runs elevated). The real-time trace session only runs while a game is
/// watched, and is stopped again afterwards (or replaced at the next start if GearTray crashed).
/// </summary>
public static unsafe class FpsCounter
{
    private const string MainSessionName = "GearTray FPS", TestSessionName = "GearTray FPS test";
    // The session this process uses: the CLI's tests use their own, so they don't stop the running GearTray's.
    private static string SessionName = MainSessionName;
    private static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9Provider = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid DxgKrnlProvider = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    private const ushort DxgiPresentStart = 42, DxgiPresentMpoStart = 55, D3D9PresentStart = 1;
    // DxgKrnl: the event counted as one frame for OpenGL / Vulkan, under its "Present" keyword (settable for --fps-watch).
    internal static ushort KernelPresent = 184;
    private const ulong DxgKrnlPresentKeyword = 0x8000000;
    private const int KernelAfterMs = 5000; // how long a watched game may show no DirectX present before DxgKrnl is added

    // x64 layouts (evntrace.h / evntcons.h)
    private const int PropertiesSize = 120, LoggerNameOffsetField = 116, LogfileSize = 448;
    private const uint WNODE_FLAG_TRACED_GUID = 0x00020000, EVENT_TRACE_REAL_TIME_MODE = 0x100;
    private const uint PROCESS_TRACE_MODE_REAL_TIME = 0x100, PROCESS_TRACE_MODE_RAW_TIMESTAMP = 0x1000, PROCESS_TRACE_MODE_EVENT_RECORD = 0x10000000;
    private const uint EVENT_CONTROL_CODE_DISABLE_PROVIDER = 0, EVENT_CONTROL_CODE_ENABLE_PROVIDER = 1, EVENT_TRACE_CONTROL_STOP = 1, ERROR_ALREADY_EXISTS = 183;
    private const uint EVENT_FILTER_TYPE_EVENT_ID = 0x80000200, ENABLE_TRACE_PARAMETERS_VERSION_2 = 2;
    private const ulong INVALID_PROCESSTRACE_HANDLE = ulong.MaxValue;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern uint StartTraceW(out ulong handle, string name, byte* properties);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern uint ControlTraceW(ulong handle, string? name, byte* properties, uint control);
    [DllImport("advapi32.dll")] private static extern uint EnableTraceEx2(ulong handle, Guid* provider, uint control, byte level, ulong matchAny, ulong matchAll, uint timeout, IntPtr parameters);
    [DllImport("advapi32.dll")] private static extern ulong OpenTraceW(byte* logfile);
    [DllImport("advapi32.dll")] private static extern uint ProcessTrace(ulong* handles, uint count, IntPtr start, IntPtr end);
    [DllImport("advapi32.dll")] private static extern uint CloseTrace(ulong handle);

    private static readonly object Gate = new();       // session start/stop
    private static readonly object StampGate = new();  // the counters, also taken by the ETW callback
    private static ulong _session, _trace;
    private static Thread? _thread;
    private static IntPtr _loggerName;
    private static byte* _logfile;                     // EVENT_TRACE_LOGFILEW, kept until the trace is closed
    private static long _retryAt; // after a failed start: not again before this (Environment.TickCount64)
    private static DateTime _idleSince = DateTime.MaxValue;

    // Present timestamps (QPC) of the watched process, newest last; or per-process counts while surveying.
    private static volatile uint _pid;
    private static readonly long[] Stamps = new long[4096];
    private static int _stampCount;
    private static Dictionary<uint, int>? _survey;
    private static Dictionary<(uint Pid, ushort Id), int>? _kernelSurvey;
    // DxgKrnl: whether it's enabled in the session; whether the watched process has made a DirectX present (then only
    // those count, for good); whether its stamps so far came from DxgKrnl; when it started being watched.
    private static bool _kernelOn;
    private static long _kernelRetryAt;  // after a failed add: not again before this (Environment.TickCount64)
    private static uint _kernelWarnedPid; // the watched process the failed add was last logged for
    private static volatile bool _runtimeSeen;
    private static bool _kernelStamps;
    private static long _watchSince;
    private static long _kernelEvents; // DxgKrnl events that reached the callback (diagnostics)
    // For the average: frames and time while the game kept drawing (gaps over a second, like alt-tab, don't count).
    private static long _activeFrames, _activeTicks, _lastStamp;
    // Since the watched process was first seen: frame times in 0.1 ms steps (up to 200 ms; slower ones in the last
    // step), for the session's 1% low, and the hitches (frames over 50 ms while it kept drawing).
    private static readonly int[] Histogram = new int[2000];
    private static int _hitches;
    // How far DrainFrameTimes has read the stamps.
    private static int _drained;

    /// <summary>Count frames of this process (0 = none). The trace stops after ~10 s without a process to watch.</summary>
    public static void Watch(uint pid)
    {
        lock (Gate)
        {
            if (pid == 0)
            {
                _pid = 0;
                if (_session == 0) return;
                SetKernelLocked(false, why: "no game to watch");
                if (_idleSince == DateTime.MaxValue) _idleSince = DateTime.UtcNow;
                else if (DateTime.UtcNow - _idleSince > TimeSpan.FromSeconds(10)) StopLocked();
                return;
            }
            _idleSince = DateTime.MaxValue;
            if (pid != _pid)
            {
                lock (StampGate)
                {
                    _pid = pid;
                    ResetStampsLocked();
                    _runtimeSeen = false;
                }
                _watchSince = Environment.TickCount64;
            }
            if (_session != 0 && _thread is { IsAlive: false })
            {
                // The trace ended under us (the session was stopped from outside): clean up, so it's started afresh.
                Log.Info("FPS: the trace session ended unexpectedly, starting it again");
                StopLocked();
            }
            if (_session == 0 && Environment.TickCount64 >= _retryAt) StartLocked();
            if (_session != 0)
                SetKernelLocked(!_runtimeSeen && Environment.TickCount64 - _watchSince >= KernelAfterMs,
                    why: _runtimeSeen ? $"the game (pid {pid}) makes DirectX presents after all, counted from those" : $"another game to watch (pid {pid})");
        }
    }

    private static void ResetStampsLocked()
    {
        _stampCount = _drained = _hitches = 0;
        _activeFrames = _activeTicks = _lastStamp = 0;
        _kernelStamps = false;
        Array.Clear(Histogram);
    }

    /// <summary>Adds DxgKrnl's present event to the session, or takes it away again (under Gate); why goes in the log when it's taken away.</summary>
    private static void SetKernelLocked(bool on, bool allEvents = false, string? why = null)
    {
        if (on == _kernelOn) return;
        // After a failed add, not again for a minute (Watch asks every second while the game runs).
        if (on && !allEvents && Environment.TickCount64 < _kernelRetryAt) return;
        var g = DxgKrnlProvider;
        uint rc;
        if (!on) rc = EnableTraceEx2(_session, &g, EVENT_CONTROL_CODE_DISABLE_PROVIDER, 0, 0, 0, 0, IntPtr.Zero);
        else if (allEvents) rc = EnableTraceEx2(_session, &g, EVENT_CONTROL_CODE_ENABLE_PROVIDER, 4, DxgKrnlPresentKeyword, 0, 0, IntPtr.Zero);
        else rc = EnableFiltered(DxgKrnlProvider, 4, DxgKrnlPresentKeyword, [KernelPresent]); // only KernelPresent reaches the session
        if (rc != 0)
        {
            if (!on) Log.Warn($"FPS: removing the graphics kernel's presents failed ({rc})");
            else
            {
                _kernelRetryAt = Environment.TickCount64 + 60_000;
                if (_kernelWarnedPid != _pid)
                {
                    _kernelWarnedPid = _pid;
                    Log.Warn($"FPS: adding the graphics kernel's presents failed ({rc}); trying again every minute");
                }
                return;
            }
        }
        _kernelOn = on;
        if (allEvents) return;
        if (on) Log.Info($"FPS: no DirectX presents from the game (pid {_pid}) for {KernelAfterMs / 1000} s, counting the graphics kernel's (OpenGL / Vulkan)");
        else Log.Info($"FPS: graphics kernel's presents off again: {why ?? "stopped"}");
    }

    /// <summary>
    /// Enables a provider in the session with an event-ID filter, so only those events reach it (applied where the
    /// event is written, so the rest cost nothing). Returns EnableTraceEx2's result. Call with Gate held.
    /// </summary>
    private static uint EnableFiltered(Guid provider, byte level, ulong keywords, ReadOnlySpan<ushort> eventIds)
    {
        int size = 4 + 2 * eventIds.Length;  // EVENT_FILTER_EVENT_ID
        byte* ids = stackalloc byte[size];
        ids[0] = 1;                          // FilterIn
        ids[1] = 0;                          // Reserved
        *(ushort*)(ids + 2) = (ushort)eventIds.Length; // Count
        for (int i = 0; i < eventIds.Length; i++) *(ushort*)(ids + 4 + 2 * i) = eventIds[i];
        byte* desc = stackalloc byte[16];    // EVENT_FILTER_DESCRIPTOR
        *(ulong*)desc = (ulong)ids;
        *(uint*)(desc + 8) = (uint)size;
        *(uint*)(desc + 12) = EVENT_FILTER_TYPE_EVENT_ID;
        byte* parms = stackalloc byte[48];   // ENABLE_TRACE_PARAMETERS
        new Span<byte>(parms, 48).Clear();
        *(uint*)parms = ENABLE_TRACE_PARAMETERS_VERSION_2;
        *(ulong*)(parms + 32) = (ulong)desc;
        *(uint*)(parms + 40) = 1;
        return EnableTraceEx2(_session, &provider, EVENT_CONTROL_CODE_ENABLE_PROVIDER, level, keywords, 0, 0, (IntPtr)parms);
    }

    /// <summary>
    /// Frames in the last second of the watched process's presents; its 1% low: the frame rate of the slowest 1% of
    /// frames (the 99th-percentile frame time) over the last 10 seconds; and its average since it was first seen, over
    /// the time it kept drawing. Null when it isn't presenting (or no trace); Low and Avg need enough frames first.
    /// </summary>
    public static (int? Fps, int? Low, int? Avg) Read()
    {
        // The ETW callback waits for StampGate, so only the stamps needed are copied under it (newest first, back to the
        // first one 10 s or more before the newest); counting and sorting happen after. ReadCopy is shared: Read is
        // only ever called from one thread (the PC sampler's, or the CLI's --fps-watch in its own process).
        long latest, freq = Stopwatch.Frequency;
        int? avg;
        int n = 0;
        lock (StampGate)
        {
            if (_session == 0 || _stampCount == 0) return (null, null, null);
            int mask = Stamps.Length - 1, oldest = Math.Max(0, _stampCount - Stamps.Length);
            latest = Stamps[(_stampCount - 1) & mask];
            if (Stopwatch.GetTimestamp() - latest > 3 * freq) return (null, null, null); // nothing for 3 s: minimized, paused or not DXGI
            avg = _activeTicks >= 5 * freq ? (int)Math.Round(_activeFrames * (double)freq / _activeTicks) : null;
            for (int i = _stampCount - 1; i >= oldest; i--)
            {
                long t = Stamps[i & mask];
                ReadCopy[n++] = t;
                if (t <= latest - 10 * freq) break;
            }
        }
        // ReadCopy[k] is a stamp and ReadCopy[k + 1] the one before it; only the last copied one can be 10 s old, and it
        // only serves as the start of the interval before it. Intervals overwrite the stamps in place.
        int frames = 0, count = n - 1;
        for (int k = 0; k < count; k++)
        {
            long t = ReadCopy[k];
            if (t > latest - freq) frames++;
            ReadCopy[k] = t - ReadCopy[k + 1];
        }
        int? low = null;
        if (count >= 100)
        {
            Array.Sort(ReadCopy, 0, count);
            long p99 = ReadCopy[(int)Math.Ceiling(count * 0.99) - 1];
            if (p99 > 0) low = (int)Math.Round(freq / (double)p99);
        }
        return (frames, low, avg);
    }

    private static readonly long[] ReadCopy = new long[Stamps.Length];

    /// <summary>
    /// The watched process since it was first seen: frames counted while it kept drawing, its 1% low (from the frame
    /// time of the slowest 1% of all those frames) and how many frames took over 50 ms. Null before 100 frames.
    /// </summary>
    public static (long Frames, int Low, int Hitches)? SessionFrames()
    {
        lock (StampGate)
        {
            if (_activeFrames < 100) return null;
            long slowest = _activeFrames / 100, seen = 0;
            int bucket = Histogram.Length - 1;
            for (; bucket > 0; bucket--)
            {
                seen += Histogram[bucket];
                if (seen >= slowest) break;
            }
            double ms = (bucket + 1) / 10.0; // the bucket's upper edge
            return (_activeFrames, (int)Math.Round(1000 / ms), _hitches);
        }
    }

    /// <summary>Adds the frame times (ms) of the watched process since the previous call.</summary>
    public static void DrainFrameTimes(List<float> into)
    {
        lock (StampGate)
        {
            if (_drained > _stampCount || _stampCount - _drained >= Stamps.Length) _drained = Math.Max(0, _stampCount - Stamps.Length + 1);
            int mask = Stamps.Length - 1;
            double toMs = 1000.0 / Stopwatch.Frequency;
            for (int i = Math.Max(_drained, 1); i < _stampCount; i++)
                into.Add((float)((Stamps[i & mask] - Stamps[(i - 1) & mask]) * toMs));
            _drained = _stampCount;
        }
    }

    /// <summary>
    /// Diagnostics: DirectX presents per second of every process, measured for the given time; with kernel, also every
    /// DxgKrnl "Present" event per second by process and event ID, and all DxgKrnl events that reached the callback.
    /// </summary>
    public static (List<(uint Pid, double PerSecond)> Runtime, List<(uint Pid, ushort Id, double PerSecond)> Kernel, double KernelCallbacks)
        Survey(int seconds, bool kernel = false)
    {
        lock (StampGate) { _survey = []; _kernelSurvey = kernel ? [] : null; }
        lock (Gate)
        {
            if (_session == 0) StartLocked();
            if (kernel && _session != 0) SetKernelLocked(true, allEvents: true);
        }
        long before = Interlocked.Read(ref _kernelEvents);
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        double callbacks = (Interlocked.Read(ref _kernelEvents) - before) / (double)seconds;
        List<(uint, double)> runtime;
        List<(uint, ushort, double)> byId = [];
        lock (StampGate)
        {
            runtime = _survey!.Select(kv => (kv.Key, kv.Value / (double)seconds)).OrderByDescending(x => x.Item2).ToList();
            if (_kernelSurvey is not null)
                byId = _kernelSurvey.Select(kv => (kv.Key.Pid, kv.Key.Id, kv.Value / (double)seconds)).OrderByDescending(x => x.Item3).ToList();
            _survey = null;
            _kernelSurvey = null;
        }
        Stop();
        return (runtime, byId, callbacks);
    }

    /// <summary>Diagnostics: DxgKrnl events that reached the callback so far.</summary>
    public static long KernelEvents => Interlocked.Read(ref _kernelEvents);

    /// <summary>Diagnostics: whether DxgKrnl's presents are in the session right now.</summary>
    public static bool KernelOn { get { lock (Gate) return _kernelOn; } }

    public static void Stop()
    {
        lock (Gate) StopLocked();
    }

    private static void StartLocked()
    {
        try
        {
            uint rc = StartSession(out _session);
            if (rc == ERROR_ALREADY_EXISTS)
            {
                StopSession(); // left over from a GearTray that didn't exit cleanly
                rc = StartSession(out _session);
            }
            if (rc != 0) { Fail($"StartTrace failed ({rc})"); return; }

            EnableRuntime(DxgiProvider, [DxgiPresentStart, DxgiPresentMpoStart]);
            EnableRuntime(D3D9Provider, [D3D9PresentStart]);

            _loggerName = Marshal.StringToHGlobalUni(SessionName);
            _logfile = (byte*)NativeMemory.AllocZeroed(LogfileSize);
            *(IntPtr*)(_logfile + 8) = _loggerName;                                                        // LoggerName
            // ProcessTraceMode. RAW_TIMESTAMP: without it ETW turns EVENT_HEADER.TimeStamp into system time (FILETIME),
            // though the session asks for QPC stamps; the stamps are compared with Stopwatch.GetTimestamp() (QPC), so
            // they must stay raw QPC ticks, in Stopwatch.Frequency units.
            *(uint*)(_logfile + 28) = PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD | PROCESS_TRACE_MODE_RAW_TIMESTAMP;
            *(IntPtr*)(_logfile + 424) = (IntPtr)(delegate* unmanaged<byte*, void>)&OnEvent;              // EventRecordCallback
            _trace = OpenTraceW(_logfile);
            if (_trace == INVALID_PROCESSTRACE_HANDLE) { Fail("OpenTrace failed"); StopLocked(); return; }

            ulong trace = _trace;
            _thread = new Thread(() =>
            {
                ulong h = trace;
                ProcessTrace(&h, 1, IntPtr.Zero, IntPtr.Zero); // returns when the session stops
            }) { IsBackground = true, Name = "GearTray FPS trace" };
            _thread.Start();
            if (_retryAt != 0) Log.Info("FPS counter works again");
            _retryAt = 0;
            Log.Info("FPS counter started");
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    /// <summary>Enables a DirectX runtime provider for just its present events; unfiltered if the filter is refused, so FPS isn't lost over it.</summary>
    private static void EnableRuntime(Guid provider, ReadOnlySpan<ushort> eventIds)
    {
        uint rc = EnableFiltered(provider, 5 /* verbose */, ulong.MaxValue, eventIds);
        if (rc == 0) return;
        Log.Info($"FPS: provider {provider} refused the event filter ({rc}), enabling it unfiltered");
        var g = provider;
        rc = EnableTraceEx2(_session, &g, EVENT_CONTROL_CODE_ENABLE_PROVIDER, 5 /* verbose */, ulong.MaxValue, 0, 0, IntPtr.Zero);
        if (rc != 0) Log.Warn($"FPS: enabling provider {provider} failed ({rc})");
    }

    private static uint StartSession(out ulong session)
    {
        int size = PropertiesSize + (SessionName.Length + 1) * 2;
        byte* p = stackalloc byte[size];
        new Span<byte>(p, size).Clear();
        *(uint*)(p + 0) = (uint)size;                     // Wnode.BufferSize
        *(uint*)(p + 40) = 1;                             // Wnode.ClientContext: QPC timestamps
        *(uint*)(p + 44) = WNODE_FLAG_TRACED_GUID;        // Wnode.Flags
        *(uint*)(p + 48) = 64;                            // BufferSize (KB)
        *(uint*)(p + 52) = 4;                             // MinimumBuffers
        *(uint*)(p + 56) = 16;                            // MaximumBuffers
        *(uint*)(p + 64) = EVENT_TRACE_REAL_TIME_MODE;    // LogFileMode
        *(uint*)(p + 68) = 1;                             // FlushTimer (s)
        *(uint*)(p + LoggerNameOffsetField) = PropertiesSize;
        return StartTraceW(out session, SessionName, p);
    }

    private static void StopSession() => StopSession(SessionName);

    private static void StopSession(string name)
    {
        int size = PropertiesSize + (name.Length + 1) * 2 + 1024;
        byte* p = stackalloc byte[size];
        new Span<byte>(p, size).Clear();
        *(uint*)(p + 0) = (uint)size;
        *(uint*)(p + LoggerNameOffsetField) = PropertiesSize;
        ControlTraceW(0, name, p, EVENT_TRACE_CONTROL_STOP);
    }

    private static void StopLocked()
    {
        if (_session != 0)
        {
            StopSession();
            _session = 0;
        }
        _kernelOn = false; // went with the session
        bool ended = _thread?.Join(2000) ?? true;
        _thread = null;
        if (_trace != 0 && _trace != INVALID_PROCESSTRACE_HANDLE) CloseTrace(_trace);
        _trace = 0;
        if (ended)
        {
            // Only freed once the trace thread is done with them; otherwise a few hundred bytes are left behind.
            if (_loggerName != IntPtr.Zero) Marshal.FreeHGlobal(_loggerName);
            if (_logfile != null) NativeMemory.Free(_logfile);
        }
        _loggerName = IntPtr.Zero;
        _logfile = null;
        lock (StampGate) _stampCount = 0;
        _idleSince = DateTime.MaxValue;
    }

    private static void Fail(string why)
    {
        bool first = _retryAt == 0;
        _retryAt = Environment.TickCount64 + 60_000; // not every second: once a minute while a game runs
        if (first) Log.Warn($"FPS counter unavailable: {why}; trying again every minute while a game runs");
    }

    /// <summary>
    /// Stops the "GearTray FPS" trace session left running by a GearTray that didn't exit (for the uninstaller), and a
    /// leftover "GearTray FPS test" one of the CLI; never the session this process is running itself.
    /// </summary>
    public static void StopLeftoverSession()
    {
        lock (Gate)
            foreach (var name in new[] { MainSessionName, TestSessionName })
                if (_session == 0 || name != SessionName) StopSession(name);
    }

    /// <summary>
    /// For the CLI's FPS tests: use the "GearTray FPS test" session, so starting it doesn't stop the running GearTray's
    /// (StartLocked stops an existing session of its name). Call before the first Watch or Survey.
    /// </summary>
    public static void UseTestSession()
    {
        lock (Gate)
        {
            if (_session != 0) StopLocked(); // stopped under the name it was started with
            SessionName = TestSessionName;
        }
    }

    /// <summary>ETW callback (on the trace thread): EVENT_RECORD.EventHeader has ProcessId at 12, TimeStamp at 16, ProviderId at 24, Id at 40.</summary>
    [UnmanagedCallersOnly]
    private static void OnEvent(byte* record)
    {
        ushort id = *(ushort*)(record + 40);
        Guid provider = *(Guid*)(record + 24);
        uint pid = *(uint*)(record + 12);
        if (provider == DxgKrnlProvider)
        {
            Interlocked.Increment(ref _kernelEvents);
            lock (StampGate)
            {
                if (_kernelSurvey is not null) { _kernelSurvey[(pid, id)] = _kernelSurvey.GetValueOrDefault((pid, id)) + 1; return; }
                if (id != KernelPresent || pid != _pid || _runtimeSeen || _survey is not null) return;
                _kernelStamps = true;
                AddStampLocked(*(long*)(record + 16));
            }
            return;
        }
        if (id != DxgiPresentStart && id != DxgiPresentMpoStart && id != D3D9PresentStart) return;
        bool present = provider == DxgiProvider ? id != D3D9PresentStart : provider == D3D9Provider && id == D3D9PresentStart;
        if (!present) return;
        lock (StampGate)
        {
            if (_survey is not null)
            {
                _survey[pid] = _survey.GetValueOrDefault(pid) + 1;
                return;
            }
            if (pid != _pid) return;
            if (!_runtimeSeen)
            {
                _runtimeSeen = true;                     // DirectX from now on; DxgKrnl goes at the next Watch
                if (_kernelStamps) ResetStampsLocked();  // don't mix the two kinds of stamps
            }
            AddStampLocked(*(long*)(record + 16));
        }
    }

    private static void AddStampLocked(long stamp)
    {
        Stamps[_stampCount & (Stamps.Length - 1)] = stamp;
        _stampCount++;
        long gap = stamp - _lastStamp;
        if (_lastStamp != 0 && gap > 0 && gap < Stopwatch.Frequency)
        {
            _activeTicks += gap;
            _activeFrames++;
            long tenths = gap * 10_000 / Stopwatch.Frequency;
            Histogram[(int)Math.Min(tenths, Histogram.Length - 1)]++;
            if (tenths > 500) _hitches++;
        }
        _lastStamp = stamp;
    }
}
