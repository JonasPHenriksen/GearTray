using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using GearTray.Devices;
using GearTray.Input;

namespace GearTray.Util;

/// <summary>
/// The PC's history for the Insights tab and for later analysis: CSV files in Log.Directory\history (README.txt there
/// lists them). Fed by the shared PcSampler once a second (in games every second becomes a row; on the desktop a
/// minute becomes one row of averages and maxima), by the tray (batteries, devices, sleep and wake) and by an hourly
/// upkeep on a low-priority thread (Windows' problem reports, the hardware list and disks once a day, summaries,
/// compression and cleanup). Rows are kept in memory and written every 30 seconds, so the disk is touched rarely.
/// Never records key presses, input of any kind, window titles, which programs are used, media, the screen, sound,
/// serial numbers, network addresses or places. Program names appear only in "busy" events (BusyWatch): the busiest
/// few while the PC is busy without a game or a game stutters.
/// </summary>
public sealed class History : IDisposable
{
    public static string DefaultDirectory => Path.Combine(Log.Directory, "history");

    public const string PerfHeader = "time,seconds,game,cpu,cpu_max,cpu_core_max,cpu_temp,cpu_temp_max,gpu,gpu_max,gpu_temp,gpu_temp_max," +
                                     "gpu_power_w,gpu_clock_mhz,gpu_mem_clock_mhz,gpu_fan,gpu_limit,ram_gb,vram_gb,fps,fps_low,down_mbs,up_mbs";
    public const string SessionHeader = "start,end,minutes,game,fps_avg,fps_1pct_low,hitches,limited_by,cpu_avg,cpu_core_max,cpu_temp_max," +
                                        "gpu_avg,gpu_temp_max,gpu_power_avg_w,vram_max_gb,ram_max_gb";
    public const string DailyHeader = "date,hours_on,gaming_minutes,sessions,cpu_avg,cpu_temp_max,gpu_avg,gpu_temp_max,gpu_power_avg_w,fps_avg,down_gb,up_gb";
    public const string EventHeader = "time,kind,text";
    public const string BatteryHeader = "time,device,percent,charging";
    public const string DiskHeader = "date,disk,model,size_gb,free_gb,drives,temp_c,wear_pct,spare_pct,media_errors,power_on_hours,unsafe_shutdowns";

    public string Directory { get; }
    private readonly Func<HistorySettings> _settings;
    private readonly Func<IEnumerable<GearDevice>> _devices;
    private readonly Func<string, bool> _isGame;
    private readonly object _gate = new();
    private readonly object _writeGate = new();
    private readonly Dictionary<string, StringBuilder> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _headers = new(StringComparer.OrdinalIgnoreCase); // each file's first line
    private DateTime _flushedAt = DateTime.UtcNow;
    private volatile bool _running; // Start has run: open.json is written from then until Stop
    private int _flushing; // flushes that have taken rows and not yet written them (Cleanup leaves files alone meanwhile)
    private int _cleaning; // a Cleanup is running
    private Agg? _minute;
    private DateTime _minuteStart;
    private Session? _session;
    private readonly Dictionary<string, (int Percent, bool Charging)> _battery = [];
    private readonly Dictionary<string, bool> _connected = [];
    private readonly List<float> _frames = [];
    private System.Threading.Timer? _upkeep;
    private int _upkeepBusy;
    private readonly BusyWatch _busy;
    private bool _busyOn;

    /// <param name="devices">The peripherals, for the hardware list (read on the upkeep thread; only names and details).</param>
    /// <param name="isGame">Whether a program path is a game: only games' crashes are recorded.</param>
    public History(string directory, Func<HistorySettings> settings, Func<IEnumerable<GearDevice>> devices, Func<string, bool> isGame)
    {
        Directory = directory;
        _settings = settings;
        _devices = devices;
        _isGame = isGame;
        _busy = new BusyWatch((time, text) => { lock (_gate) Add($"events-{time:yyyy-MM}.csv", EventHeader, Csv.Line(time, "busy", text)); },
            () => FpsCounter.SessionFrames()?.Hitches, alert: (category, title, text) => Alert(category, title, text));
    }

    // ---------- notifications ----------

    /// <summary>
    /// Something looks wrong (title, text, and the tab or block it's about): raised on any thread; the tray shows it as a
    /// notification.
    /// </summary>
    public event Action<string, string, string>? AlertRaised;

    /// <summary>A program that can be switched off on the PC tab leads there, everything else to Insights.</summary>
    internal static string Target(string category, string text) => category == "startup"
        && System.Text.RegularExpressions.Regex.IsMatch(text, @"^(Run key entry|startup folder item) .+ \((you|all users|all users, 32-bit)\): ") ? "pc.startup" : "insights";

    private readonly object _alertGate = new();
    private readonly Dictionary<string, DateTime> _alertedAt = [];
    private List<(string Category, string Title, string Text)>? _alertBatch;
    private int _alertBatchThread; // the upkeep thread that gathers _alertBatch

    private static bool On(HistorySettings cfg, string category) => category switch
    {
        "security" => cfg.NotifySecurity,
        "startup" => cfg.NotifyStartup,
        "problems" => cfg.NotifyProblems,
        "busy" => cfg.NotifyBusy,
        "hot" => cfg.NotifyHot,
        _ => false,
    };

    /// <summary>
    /// A notification, if its kind is switched on: none for things over a day old (the first look back 30 days), the
    /// live ones (busy, hot) at most once an hour per title, and the hourly upkeep's ones gathered into one.
    /// </summary>
    private void Alert(string category, string title, string text, DateTime? happened = null)
    {
        var cfg = _settings();
        if (!cfg.Enabled || !cfg.Notify || !On(cfg, category)) return;
        if (happened is DateTime t && DateTime.Now - t > TimeSpan.FromHours(24)) return;
        lock (_alertGate)
        {
            if (category is "busy" or "hot")
            {
                if (_alertedAt.TryGetValue(title, out var last) && DateTime.Now - last < TimeSpan.FromHours(1)) return;
                _alertedAt[title] = DateTime.Now;
            }
            // Only the upkeep's own finds wait for its end; the sampler's live alerts (busy, hot, memory) go out now.
            if (_alertBatch is not null && Environment.CurrentManagedThreadId == _alertBatchThread) { _alertBatch.Add((category, title, text)); return; }
        }
        AlertRaised?.Invoke(title, text, Target(category, text));
    }

    /// <summary>The upkeep's notifications as one: a single one as it is, several as a count and their first lines.</summary>
    private void FlushAlerts()
    {
        List<(string Category, string Title, string Text)> batch;
        lock (_alertGate)
        {
            batch = _alertBatch ?? [];
            _alertBatch = null;
        }
        if (batch.Count == 0) return;
        if (batch.Count == 1) { AlertRaised?.Invoke(batch[0].Title, batch[0].Text, Target(batch[0].Category, batch[0].Text)); return; }
        var kinds = batch.Select(b => b.Category).Distinct().ToList();
        string title = kinds.Count > 1 ? $"{batch.Count} things to look at" : kinds[0] switch
        {
            "security" => $"Microsoft Defender: {batch.Count} alerts",
            "startup" => $"{batch.Count} new programs start by themselves",
            "problems" => $"Windows reported {batch.Count} problems",
            _ => $"{batch.Count} things to look at",
        };
        var targets = batch.Select(b => Target(b.Category, b.Text)).Distinct().ToList();
        AlertRaised?.Invoke(title, string.Join("\n", batch.Select(b => kinds.Count > 1 ? $"{b.Title}: {b.Text}" : b.Text)), targets is [var one] ? one : "insights");
    }

    /// <summary>What Windows reported, as a notification title, or null for kinds that aren't problems.</summary>
    internal static string? ProblemTitle(string kind, string text) => kind switch
    {
        "crash" when text.StartsWith("Blue screen", StringComparison.Ordinal) => "Windows stopped with a blue screen",
        "crash" when text.StartsWith("GearTray.exe ", StringComparison.OrdinalIgnoreCase) => "GearTray stopped unexpectedly",
        "crash" => "A game crashed",
        "shutdown" => "Windows wasn't shut down cleanly",
        "hardware" => "Hardware error",
        "driver" => "Graphics driver problem",
        "disk" => "Disk error",
        _ => null,
    };

    /// <summary>
    /// A Defender event as a notification title, or null when it needs none: what Defender dealt with itself (it shows
    /// its own notification), what you did (restoring a file), and an exclusion being removed.
    /// </summary>
    internal static string? SecurityTitle(string text)
    {
        if (!WindowsProblems.IsSecurityAlert(text)) return null;
        if (text.StartsWith("Restored from", StringComparison.Ordinal) || text.Contains("(for now: it was restored or allowed)", StringComparison.Ordinal)) return null;
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^Defender (quarantined|removed|cleaned|blocked) ")) return null;
        if (text.StartsWith("Defender now skips", StringComparison.Ordinal)) return "Something was excluded from Defender's scans";
        if (text.StartsWith("Tamper protection", StringComparison.Ordinal)) return "Tamper protection stopped a change";
        if (text.Contains("turned off", StringComparison.Ordinal)) return "Defender's protection was turned off";
        return "Microsoft Defender found a threat";
    }

    /// <summary>The "what was busy" watcher (for the cost measurement).</summary>
    internal BusyWatch Busy => _busy;

    /// <summary>Begin: the README, a "GearTray started" event, and the upkeep (first after 2 minutes, then hourly).</summary>
    public void Start()
    {
        if (_upkeep is not null) return;
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            string readme = Path.Combine(Directory, "README.txt");
            if (!File.Exists(readme) || File.ReadAllText(readme) != Readme) File.WriteAllText(readme, Readme);
        }
        catch (Exception ex) { Log.Warn("History folder: " + ex.Message); }
        RecoverUnexpectedEnd();
        _running = true; // from now on flushes keep open.json (a flush before Start would look like a crash later)
        if (_settings().Events) Event("gear", $"GearTray {Application.ProductVersion} started");
        _upkeep = new System.Threading.Timer(_ => _ = Upkeep(), null, TimeSpan.FromMinutes(2), TimeSpan.FromHours(1));
    }

    // ---------- once a second, from the sampler ----------

    public void OnSample(PcSample s)
    {
        var cfg = _settings();
        if (!cfg.Enabled || _stopped) return;
        lock (_gate)
        {
            if (cfg.Sessions || cfg.FrameTimes) TrackSession(s, cfg);
            bool perf = cfg.Performance && s.Stats is not null;
            if (perf || cfg.Network)
            {
                var stats = cfg.Performance ? s.Stats : null;
                double? down = cfg.Network ? s.Down : null, up = cfg.Network ? s.Up : null;
                if (s.Game is not null)
                {
                    EndMinute();
                    var one = new Agg();
                    one.Add(stats, down, up);
                    Add($"perf-{s.Time:yyyy-MM-dd}.csv", PerfHeader, one.Row(s.Time, s.Game.Name));
                }
                else
                {
                    var minute = new DateTime(s.Time.Year, s.Time.Month, s.Time.Day, s.Time.Hour, s.Time.Minute, 0);
                    if (_minute is not null && minute != _minuteStart) EndMinute();
                    if (_minute is null) { _minute = new Agg(); _minuteStart = minute; }
                    _minute.Add(stats, down, up);
                }
            }
        }
        // Outside _gate: the watcher has its own lock and takes _gate when it writes.
        // Uploads are watched only while the network is being recorded.
        if (cfg.BusyPrograms) { _busyOn = true; _busy.OnSample(cfg.Network ? s : s with { Up = null }); }
        else if (_busyOn) { _busyOn = false; _busy.Finish(); }
        if (DateTime.UtcNow - _flushedAt > TimeSpan.FromSeconds(30)) Flush();
    }

    private void EndMinute()
    {
        if (_minute is { Seconds: > 0 } m) Add($"perf-{_minuteStart:yyyy-MM-dd}.csv", PerfHeader, m.Row(_minuteStart, null));
        _minute = null;
    }

    private sealed class Session
    {
        public required GameSession Game;
        public DateTime Start, Last;
        /// <summary>
        /// The session's length: one reading a second while the game runs, so a count of them. Unlike end − start it
        /// doesn't count a night the PC slept with the game open, and the clock going back an hour can't change it.
        /// </summary>
        public TimeSpan Length => TimeSpan.FromSeconds(Agg.Seconds);
        public readonly Agg Agg = new();
        public readonly Dictionary<string, int> Bound = [];
        public (long Frames, int Low, int Hitches)? Frames;
        public int? FpsAvg;
        public string? FrameFile;
    }

    private void TrackSession(PcSample s, HistorySettings cfg)
    {
        var game = s.Game;
        if (_session is not null && (game is null || game.Pid != _session.Game.Pid || game.CreatedFileTime != _session.Game.CreatedFileTime))
            EndSession();
        if (game is null) return;
        if (_session is null)
        {
            _session = new Session { Game = game, Start = s.Time, Last = s.Time };
            if (cfg.Events) Event("game", $"{game.Name} started");
        }
        var ses = _session;
        ses.Last = s.Time;
        ses.Agg.Add(s.Stats, null, null);
        if (s.Stats is { Fps: > 0 } st)
        {
            string bound = st.Gpu >= 95 ? "GPU" : st.CpuCoreMax >= 90 ? "CPU" : st.Gpu < 80 && st.CpuCoreMax < 80 ? "cap" : "mixed";
            ses.Bound[bound] = ses.Bound.GetValueOrDefault(bound) + 1;
            ses.Frames = FpsCounter.SessionFrames() ?? ses.Frames;
            ses.FpsAvg = st.FpsAvg ?? ses.FpsAvg;
            if (cfg.FrameTimes)
            {
                _frames.Clear();
                FpsCounter.DrainFrameTimes(_frames);
                if (_frames.Count > 0)
                {
                    ses.FrameFile ??= Path.Combine("frametimes", $"{ses.Start:yyyy-MM-dd HHmm} {SafeName(game.Name)}.csv");
                    var sb = new StringBuilder(_frames.Count * 6);
                    foreach (var f in _frames) sb.Append(f.ToString("0.##", CultureInfo.InvariantCulture)).Append('\n');
                    Add(ses.FrameFile, "ms", sb.ToString(), raw: true);
                }
            }
        }
    }

    private void EndSession()
    {
        var ses = _session;
        _session = null;
        if (ses is null) return;
        var cfg = _settings();
        if (cfg.Events) Event("game", $"{ses.Game.Name} ended after {Duration(ses.Length)}");
        if (cfg.Sessions && SessionLine(ses) is string line) Add("sessions.csv", SessionHeader, line);
        Flush();
    }

    /// <summary>
    /// The sessions.csv row for a session, or null when it's too short to keep (under half a minute). Its length is
    /// the time the PC was awake (a PC put to sleep with the game open doesn't count the night, and the clock going
    /// back an hour in October can't make it negative).
    /// </summary>
    private static string? SessionLine(Session ses)
    {
        double minutes = ses.Length.TotalMinutes;
        if (minutes < 0.5) return null;
        var a = ses.Agg;
        string? limited = null;
        int total = ses.Bound.Values.Sum();
        if (total > 0)
        {
            var top = ses.Bound.MaxBy(kv => kv.Value);
            limited = $"{top.Key} {100 * top.Value / total}%";
        }
        return Csv.Line(ses.Start, ses.Last, Math.Round(minutes, 1), ses.Game.Name,
            ses.FpsAvg ?? a.Fps.Avg, ses.Frames?.Low, ses.Frames?.Hitches, limited, a.Cpu.Avg, a.CpuCore.Max, a.CpuTemp.Max,
            a.Gpu.Avg, a.GpuTemp.Max, a.GpuPower.Avg, a.Vram.Max, a.Ram.Max);
    }

    private static string SafeName(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(s.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return clean.Length > 60 ? clean[..60] : clean;
    }

    public static string Duration(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{Math.Max(1, (int)Math.Round(t.TotalMinutes))} min";

    // ---------- from the tray ----------

    /// <summary>A battery reading; written when the level or charging changes. Null = unknown right now (not written).</summary>
    public void Battery(string device, BatteryInfo? b)
    {
        var cfg = _settings();
        if (!cfg.Enabled || !cfg.Batteries || b is null) return;
        lock (_gate)
        {
            if (_battery.TryGetValue(device, out var last) && last == (b.Percent, b.Charging)) return;
            _battery[device] = (b.Percent, b.Charging);
            var now = DateTime.Now;
            Add($"batteries-{now:yyyy-MM}.csv", BatteryHeader, Csv.Line(now, device, b.Percent, b.Charging));
        }
    }

    /// <summary>Which devices are connected now; writes the ones that came or went.</summary>
    public void Devices(IEnumerable<(string Name, bool Connected)> devices)
    {
        var cfg = _settings();
        if (!cfg.Enabled || !cfg.Events) return;
        lock (_gate)
        {
            foreach (var (name, on) in devices)
            {
                bool known = _connected.TryGetValue(name, out bool was);
                _connected[name] = on;
                if (known ? was != on : on) Event("device", $"{name} {(on ? "connected" : "disconnected")}");
            }
        }
    }

    /// <summary>Sleep, wake, displays on/off and the like (kind "power"), or any other kind.</summary>
    public void Note(string kind, string text)
    {
        var cfg = _settings();
        if (cfg.Enabled && cfg.Events) Event(kind, text);
        if (kind == "power" && text.StartsWith("sleep", StringComparison.Ordinal)) Flush();
    }

    private void Event(string kind, string text)
    {
        var now = DateTime.Now;
        lock (_gate) Add($"events-{now:yyyy-MM}.csv", EventHeader, Csv.Line(now, kind, text));
    }

    // ---------- writing ----------

    /// <summary>Queue a line (or, raw, ready-made text) for a file; the header goes in when it's written to a new file.</summary>
    private void Add(string file, string header, string line, bool raw = false)
    {
        lock (_gate)
        {
            if (!_pending.TryGetValue(file, out var sb)) _pending[file] = sb = new StringBuilder();
            _headers[file] = header;
            sb.Append(line);
            if (!raw) sb.Append('\n');
        }
    }

    /// <summary>Files that couldn't be written last time (open in Excel, which locks them): rows wait in memory.</summary>
    private readonly HashSet<string> _failing = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxWaitingChars = 16_000_000; // ~30 hours of one-second game rows for one file

    /// <summary>
    /// Write what's queued (every 30 s, at a game's end, before sleep and at exit). A file that can't be written right
    /// now (Excel keeps an open CSV locked) keeps its rows queued and gets them at a later flush, in order.
    /// </summary>
    public void Flush()
    {
        // Lock order: _gate is never taken while _writeGate is held (EndSession flushes while holding _gate).
        List<(string File, string Header, string Text)> work;
        OpenState? open;
        lock (_gate)
        {
            _flushedAt = DateTime.UtcNow;
            work = _pending.Where(kv => kv.Value.Length > 0).Select(kv => (kv.Key, _headers[kv.Key], kv.Value.ToString())).ToList();
            foreach (var sb in _pending.Values) sb.Clear();
            DropIdle();
            open = _stopped || !_running ? null : OpenSnapshot();
            Interlocked.Increment(ref _flushing);
        }
        var failed = new List<(string File, string Text)>();
        try
        {
            lock (_writeGate)
            {
                foreach (var (file, header, text) in work)
                {
                    try
                    {
                        string path = Path.Combine(Directory, file);
                        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        Csv.Append(path, header, text);
                        if (_failing.Remove(file)) Log.Info($"History {file}: written again");
                    }
                    catch (Exception ex)
                    {
                        if (_failing.Add(file)) Log.Warn($"History {file}: {ex.Message} Keeping its rows until it can be written (is it open in another program?)");
                        failed.Add((file, text));
                    }
                }
                if (open is not null && !_stopped)
                {
                    try { SafeFile.Write(OpenPath, JsonSerializer.Serialize(open)); }
                    catch (Exception ex) { Log.Warn("History open.json: " + ex.Message); }
                }
            }
            foreach (var (file, text) in failed) Requeue(file, text);
        }
        finally { Interlocked.Decrement(ref _flushing); } // after Requeue: Cleanup sees the rows back in their buffer
    }

    /// <summary>
    /// Lets go of the emptied buffers of files no longer written (yesterday's perf file, last month's events, a finished
    /// session's frame times), so they don't keep their memory for the whole run. Call with _gate held.
    /// </summary>
    private void DropIdle()
    {
        var now = DateTime.Now;
        string perf = $"perf-{now:yyyy-MM-dd}.csv", events = $"events-{now:yyyy-MM}.csv", batteries = $"batteries-{now:yyyy-MM}.csv";
        List<string>? idle = null;
        foreach (var (file, sb) in _pending)
            if (sb.Length == 0 && !file.Equals(perf, StringComparison.OrdinalIgnoreCase) && !file.Equals(events, StringComparison.OrdinalIgnoreCase)
                && !file.Equals(batteries, StringComparison.OrdinalIgnoreCase) && !file.Equals(_session?.FrameFile, StringComparison.OrdinalIgnoreCase))
                (idle ??= []).Add(file);
        if (idle is not null) foreach (var file in idle) _pending.Remove(file);
    }

    /// <summary>Puts rows that couldn't be written back in front of anything queued for the file since.</summary>
    private void Requeue(string file, string text)
    {
        lock (_gate)
        {
            if (!_pending.TryGetValue(file, out var sb)) _pending[file] = sb = new StringBuilder();
            sb.Insert(0, text);
            if (sb.Length > MaxWaitingChars)
            {
                // Waiting far too long: drop the oldest whole lines.
                string all = sb.ToString();
                int cut = all.IndexOf('\n', all.Length - MaxWaitingChars);
                sb.Clear().Append(cut < 0 ? "" : all[(cut + 1)..]);
                Log.Warn($"History {file}: still can't be written; dropped its oldest waiting rows");
            }
        }
    }

    // ---------- an unexpected end (crash, power cut, forced shutdown) ----------

    /// <summary>Written at every flush while GearTray runs, deleted at a normal exit: if it's still there at the next
    /// start, that run ended unexpectedly. Holds the last time GearTray was alive and the game session it was in.</summary>
    private string OpenPath => Path.Combine(Directory, "open.json");

    private sealed class OpenState
    {
        public DateTime Alive { get; set; }
        public string? Game { get; set; }
        public string? SessionLine { get; set; }
        public double Minutes { get; set; }
    }

    /// <summary>What open.json should hold right now (call with _gate held).</summary>
    private OpenState OpenSnapshot()
    {
        var ses = _session;
        return new OpenState
        {
            Alive = DateTime.Now,
            Game = ses?.Game.Name,
            SessionLine = ses is not null && _settings().Sessions ? SessionLine(ses) : null,
            Minutes = ses is null ? 0 : Math.Round(ses.Length.TotalMinutes, 1),
        };
    }

    /// <summary>At start: if the last run didn't end normally, say so in the events and keep the game session it was in.</summary>
    private void RecoverUnexpectedEnd()
    {
        if (!File.Exists(OpenPath)) return;
        OpenState? state = null;
        try { state = JsonSerializer.Deserialize<OpenState>(File.ReadAllText(OpenPath)); }
        catch (Exception) { }
        // Cut short by a power cut, the very thing it's there to tell: when it was last written says when that was.
        if (state is null) try { state = new OpenState { Alive = File.GetLastWriteTime(OpenPath) }; } catch (Exception) { }
        try { File.Delete(OpenPath); } catch (Exception) { }
        if (state is null) return;
        var cfg = _settings();
        Log.Warn($"The last GearTray run ended unexpectedly (last alive {state.Alive:yyyy-MM-dd HH:mm:ss})");
        lock (_gate)
        {
            if (state.Game is not null && cfg.Events)
                Add($"events-{state.Alive:yyyy-MM}.csv", EventHeader, Csv.Line(state.Alive, "game",
                    $"{state.Game} ended after {Duration(TimeSpan.FromMinutes(state.Minutes))} (GearTray stopped with it)"));
            if (cfg.Events)
                Add($"events-{state.Alive:yyyy-MM}.csv", EventHeader, Csv.Line(state.Alive, "gear",
                    "GearTray stopped unexpectedly (crash, power cut or forced shutdown); last seen running"));
            if (state.SessionLine is not null && cfg.Sessions) Add("sessions.csv", SessionHeader, state.SessionLine);
        }
        UnexpectedEndAt = state.Alive;
    }

    /// <summary>When the previous run was last seen alive, if it ended unexpectedly (set by Start).</summary>
    public DateTime? UnexpectedEndAt { get; private set; }

    // ---------- hourly upkeep ----------

    private sealed class State
    {
        public DateTime? EventsUntil { get; set; }
        public DateTime? SecurityUntil { get; set; }
        public DateTime? ScansUntil { get; set; }
        public DateTime? LastDaily { get; set; }
        public DateTime? SummarizedUntil { get; set; }
        /// <summary>The disk warnings that last (DiskWarning.Key): each is written down and told once, and again only after it was gone.</summary>
        public List<string>? DiskWarned { get; set; }
        public List<string>? DiskTold { get; set; }
    }

    private string StatePath => Path.Combine(Directory, "state.json");
    /// <summary>The marks as last worked out: state.json can be held open by another program, and saving them then fails.</summary>
    private State? _state;

    /// <summary>Starts the upkeep on a low-priority background thread (skipped while one runs). force = the daily part too.</summary>
    public Task Upkeep(bool force = false)
    {
        if (Interlocked.Exchange(ref _upkeepBusy, 1) == 1) return Task.CompletedTask;
        var done = new TaskCompletionSource();
        var t = new Thread(() =>
        {
            lock (_alertGate) // what the upkeep finds becomes one notification at its end
            {
                _alertBatch = [];
                _alertBatchThread = Environment.CurrentManagedThreadId;
            }
            try { DoUpkeep(force); }
            catch (Exception ex) { Log.Warn("History upkeep: " + ex.Message); }
            finally
            {
                try { FlushAlerts(); } catch (Exception ex) { Log.Warn("History notifications: " + ex.Message); }
                Volatile.Write(ref _upkeepBusy, 0);
                done.SetResult();
            }
        }) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "GearTray history upkeep" };
        t.Start();
        return done.Task;
    }

    private void DoUpkeep(bool force)
    {
        var cfg = _settings();
        if (!cfg.Enabled) return;
        State state;
        lock (_writeGate)
        {
            if (_state is null)
                try { _state = JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new(); }
                catch (Exception) { _state = new(); }
            state = _state;
        }

        if (cfg.WindowsProblems)
        {
            // The first time, the last 30 days: what happened before GearTray kept a history.
            var since = state.EventsUntil ?? DateTime.Now.AddDays(-30);
            state.EventsUntil = WindowsProblems.Read(since, (time, kind, text) =>
            {
                lock (_gate) Add($"events-{time:yyyy-MM}.csv", EventHeader, Csv.Line(time, kind, text));
                if (ProblemTitle(kind, text) is string title) Alert("problems", title, text, time);
            }, _isGame);
            // Defender's findings have their own mark, so the first run after they were added also looks back 30 days.
            state.SecurityUntil = WindowsProblems.ReadDefender(state.SecurityUntil ?? DateTime.Now.AddDays(-30), (time, kind, text) =>
            {
                lock (_gate) Add($"events-{time:yyyy-MM}.csv", EventHeader, Csv.Line(time, kind, text));
                if (SecurityTitle(text) is string title) Alert("security", title, text, time);
            });
        }
        if (cfg.Startup)
        {
            // New programs that start by themselves, against the list in startup.json (the first run only lists them).
            StartupPrograms.Check(Path.Combine(Directory, "startup.json"), (time, kind, text) =>
            {
                lock (_gate) Add($"events-{time:yyyy-MM}.csv", EventHeader, Csv.Line(time, kind, text));
            }, (entry, text) =>
            {
                if (StartupPrograms.IsNotable(entry))
                    Alert("startup", "A new program starts by itself", text.Replace("Starts by itself now: the ", "", StringComparison.Ordinal));
            });
        }
        if (cfg.BusyPrograms)
        {
            // Defender's longer scans, part of "what was busy" (they explain a busy CPU with no program to blame).
            state.ScansUntil = WindowsProblems.ReadDefenderScans(state.ScansUntil ?? DateTime.Now.AddDays(-30), (time, kind, text) =>
            {
                lock (_gate) Add($"events-{time:yyyy-MM}.csv", EventHeader, Csv.Line(time, kind, text));
            });
        }

        // The readers' new marks are saved now, with their rows on disk: if a daily step fails or GearTray ends meanwhile,
        // the next upkeep mustn't write (and notify) the same events again.
        if (state != Volatile.Read(ref _state)) return; // the history was deleted meanwhile
        Flush();
        SaveState(state);

        var today = DateTime.Today;
        if (force || state.LastDaily != today)
        {
            // Each step on its own: one that fails doesn't skip the others.
            if (cfg.Hardware)
            {
                Step("hardware list", HardwareList);
                Step("disks", () => DiskRows(state));
            }
            // Just after midnight yesterday's last rows may still wait in memory, and the summary reads the files.
            Step("summary", () => { Flush(); Summarize(state); });
            Step("cleanup", () => Cleanup(cfg));
            state.LastDaily = today;
        }
        Flush();
        SaveState(state);
    }

    private void SaveState(State state)
    {
        lock (_writeGate)
        {
            if (state != _state) return; // the history was deleted meanwhile: these marks went with it
            try { SafeFile.Write(StatePath, JsonSerializer.Serialize(state), durable: true); }
            catch (Exception ex) { Log.Warn("History state: " + ex.Message); }
        }
    }

    private static void Step(string what, Action step)
    {
        try { step(); }
        catch (Exception ex) { Log.Warn($"History {what}: {ex.Message}"); }
    }

    /// <summary>The hardware list as hardware.json; what changed since the last one becomes events.</summary>
    private void HardwareList()
    {
        string path = Path.Combine(Directory, "hardware.json");
        Dictionary<string, string> old = [];
        try { old = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? []; }
        catch (Exception) { }
        var now = HardwareInventory.Collect(_devices());
        // Peripherals that aren't connected right now keep their last known entry (no "removed" every day it's off).
        foreach (var (k, v) in old)
            if (k.StartsWith("Device: ", StringComparison.Ordinal) && !now.ContainsKey(k)) now[k] = v;
        // Same for the graphics card while NVML is being set up again (a driver update in progress): unknown, not gone.
        if (!now.ContainsKey("GPU"))
            foreach (var (k, v) in old)
                if (k == "GPU" || k.StartsWith("GPU ", StringComparison.Ordinal)) now[k] = v;
        if (old.Count > 0)
        {
            foreach (var (k, v) in now)
                if (!old.TryGetValue(k, out var before)) Event("change", $"{k}: {v} (new)");
                else if (before != v) Event("change", $"{k}: {before} → {v}");
            foreach (var k in old.Keys.Where(k => !now.ContainsKey(k))) Event("change", $"{k}: {old[k]} (gone)");
        }
        SafeFile.Write(path, JsonSerializer.Serialize(now, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), durable: true);
    }

    private void DiskRows(State state)
    {
        var disks = DiskHealth.Read();
        List<string> written = state.DiskWarned ?? [], told = state.DiskTold ?? [];
        var warnings = DiskHealth.Warnings(disks, written);
        (written, told) = (DiskHealth.Lasting(warnings, disks, written), DiskHealth.Lasting(warnings, disks, told));
        bool tell = _settings() is { Notify: true, NotifyProblems: true }; // switched off: told once it's on again, if it still lasts
        foreach (var w in warnings)
        {
            if (!written.Contains(w.Key)) { Event("disk", w.Text); written.Add(w.Key); }
            if (tell && !told.Contains(w.Key)) { Alert("problems", w.Title, w.Text); told.Add(w.Key); }
        }
        (state.DiskWarned, state.DiskTold) = (written, told);

        var today = DateTime.Today;
        List<Dictionary<string, string>> before = [];
        try { before = ReadLatestDisks(Directory); } catch (Exception) { }
        // A forced or repeated daily run: today already has its rows (on disk, or waiting while disks.csv is locked).
        string date = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (before.Any(r => r.Str("date") == date)) return;
        lock (_gate)
            if (_pending.TryGetValue("disks.csv", out var waiting) && ("\n" + waiting).Contains("\n" + date + ",", StringComparison.Ordinal)) return;
        foreach (var d in disks)
        {
            Add("disks.csv", DiskHeader, Csv.Line(date, d.Name, d.Model, Math.Round(d.SizeGb),
                d.FreeGb is double f ? Math.Round(f, 1) : null, d.Drives, d.TempC, d.WearPct, d.SparePct, d.MediaErrors, d.PowerOnHours, d.UnsafeShutdowns));
            // Media errors going up (data the disk couldn't read back) is the early sign of a failing disk.
            var last = before.FirstOrDefault(r => r.Str("disk") == d.Name && r.Str("model") == d.Model);
            if (last is not null && long.TryParse(last.Str("media_errors"), out long was) && d.MediaErrors is long now && now > was)
            {
                string text = $"{d.Name} ({d.Model}, {d.Drives}): media errors went from {was} to {now}. Keep a backup of what matters on it";
                Event("disk", text);
                Alert("problems", "Disk errors went up", text);
            }
        }
    }

    /// <summary>A daily.csv row for every finished day that has rows and no summary yet.</summary>
    private void Summarize(State state)
    {
        var yesterday = DateTime.Today.AddDays(-1);
        var from = state.SummarizedUntil?.AddDays(1) ?? yesterday.AddDays(-400);
        var sessions = ReadSessions(Directory).ToList();
        for (var day = from.Date; day <= yesterday; day = day.AddDays(1))
        {
            var file = PerfFile(Directory, day);
            if (file is null) continue;
            Add("daily.csv", DailyHeader, DailyLine(day, SummarizeDay(file), sessions.Count(s => s.Start.Date == day)));
        }
        state.SummarizedUntil = yesterday;
    }

    private static string DailyLine(DateTime day, DaySummary d, int sessions) =>
        Csv.Line(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Math.Round(d.Seconds / 3600.0, 2),
            Math.Round(d.GameSeconds / 60.0), sessions, d.Cpu.Avg, d.CpuTempMax.Max, d.Gpu.Avg, d.GpuTempMax.Max, d.Power.Avg, d.Fps.Avg,
            d.DownGb, d.UpGb);

    /// <summary>
    /// A row that moved more than this many MB in the first two minutes after a wake is a pre-0.19.2 network glitch:
    /// the first reading after a wake usually counted the network adapter's whole total since Windows started (on this
    /// PC 15 to 9,282 MB/s in the wake's minute, and next to nothing the minute after), while the real traffic of those
    /// minutes was a few MB at most.
    /// </summary>
    private const double WakeSpikeMb = 100;

    /// <summary>
    /// --history-repair, while GearTray isn't running: readings recorded before GearTray checked for them are blanked
    /// in the perf files, as if there had been no reading, and those days' daily.csv rows are worked out again. That is
    /// GPU values no graphics card can have (a driver answering with garbage), network speeds faster than the links
    /// allow (linkMbs: this PC's adapters now, in MB/s), and the network spike in the first minutes after a wake (see
    /// WakeSpikeMb). Compressed (.gz) files are left as they are. Returns one line per change.
    /// </summary>
    public static List<string> Repair(string dir, double linkMbs)
    {
        var report = new List<string>();
        var changedDays = new List<DateTime>();
        var files = System.IO.Directory.GetFiles(dir, "perf-*.csv").Order().ToList();
        var firstDay = files.Select(f => DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f)[5..], "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var d) ? d : DateTime.Today).DefaultIfEmpty(DateTime.Today).Min();
        // The minutes right after each wake: the one it happened in and the next (a wake late in a minute shows in the next).
        var wakeMinutes = ReadEvents(dir, firstDay)
            .Where(e => e.Kind == "power" && e.Text == "wake")
            .Select(e => new DateTime(e.Time.Year, e.Time.Month, e.Time.Day, e.Time.Hour, e.Time.Minute, 0))
            .ToList();
        bool AfterWake(DateTime t) => wakeMinutes.Any(w => t >= w && t < w.AddMinutes(2));

        foreach (var file in files)
        {
            var lines = File.ReadAllLines(file, Encoding.UTF8);
            if (lines.Length < 2) continue;
            var header = Csv.Split(lines[0]);
            var checks = header.Select(GpuSane.ForColumn).ToArray();
            int secCol = Array.IndexOf(header, "seconds"), downCol = Array.IndexOf(header, "down_mbs"), upCol = Array.IndexOf(header, "up_mbs");
            bool changed = false;
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                var cells = Csv.Split(lines[i]);
                if (cells.Length > 0 && cells[0] == header[0]) continue;
                var bad = new List<string>();
                for (int c = 0; c < cells.Length && c < checks.Length; c++)
                {
                    if (checks[c] is not { } ok || !double.TryParse(cells[c], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || ok(v)) continue;
                    bad.Add($"{header[c]} {cells[c]}");
                    cells[c] = "";
                }
                if (downCol >= 0 && upCol >= 0 && Math.Max(downCol, upCol) < cells.Length)
                {
                    double? Num(int c) => c >= 0 && c < cells.Length && double.TryParse(cells[c], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
                    double down = Num(downCol) ?? 0, up = Num(upCol) ?? 0, secs = Num(secCol) ?? 1;
                    string? why = null;
                    if (!NetSane.Mbs(down, linkMbs) || !NetSane.Mbs(up, linkMbs)) why = "faster than the network link";
                    else if ((down * secs > WakeSpikeMb || up * secs > WakeSpikeMb)
                             && DateTime.TryParse(cells[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) && AfterWake(t))
                        why = "the spike after a wake";
                    if (why is not null)
                    {
                        bad.Add($"down_mbs {cells[downCol]}, up_mbs {cells[upCol]} ({why})");
                        cells[downCol] = cells[upCol] = "";
                    }
                }
                if (bad.Count == 0) continue;
                lines[i] = Csv.Line([.. cells]);
                changed = true;
                report.Add($"{Path.GetFileName(file)} {cells[0]}: blanked {string.Join(", ", bad)}");
            }
            if (!changed) continue;
            SafeFile.Write(file, string.Join("\n", lines) + "\n", durable: true);
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file)[5..], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                changedDays.Add(day);
        }

        string daily = Path.Combine(dir, "daily.csv");
        if (changedDays.Count > 0 && File.Exists(daily))
        {
            var sessions = ReadSessions(dir).ToList();
            var rows = File.ReadAllLines(daily, Encoding.UTF8);
            bool changed = false;
            foreach (var day in changedDays)
            {
                string prefix = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ",";
                int i = Array.FindIndex(rows, r => r.StartsWith(prefix, StringComparison.Ordinal));
                if (i < 0) continue; // not summarized yet: that happens with the repaired file
                string line = DailyLine(day, SummarizeDay(PerfFile(dir, day)!), sessions.Count(s => s.Start.Date == day));
                if (line == rows[i]) continue;
                report.Add($"daily.csv {day:yyyy-MM-dd}: {rows[i]}  →  {line}");
                rows[i] = line;
                changed = true;
            }
            if (changed) SafeFile.Write(daily, string.Join("\n", rows) + "\n", durable: true);
        }
        return report;
    }

    public sealed class DaySummary
    {
        public double Seconds, GameSeconds, DownGb, UpGb;
        public readonly Stat Cpu = new(), CpuTempMax = new(), Gpu = new(), GpuTempMax = new(), Power = new(), Fps = new();
    }

    /// <summary>Totals of one perf file (rows weighted by the seconds they cover).</summary>
    public static DaySummary SummarizeDay(string file)
    {
        var d = new DaySummary();
        foreach (var r in Csv.Rows(file))
        {
            double secs = r.Num("seconds") ?? 0;
            if (secs <= 0) continue;
            d.Seconds += secs;
            if (r.Str("game").Length > 0) d.GameSeconds += secs;
            d.Cpu.Add(r.Num("cpu"), secs);
            d.CpuTempMax.Add(r.Num("cpu_temp_max"));
            d.Gpu.Add(r.Num("gpu"), secs);
            d.GpuTempMax.Add(r.Num("gpu_temp_max"));
            d.Power.Add(r.Num("gpu_power_w"), secs);
            d.Fps.Add(r.Num("fps"), secs);
            d.DownGb += (r.Num("down_mbs") ?? 0) * secs / 1000;
            d.UpGb += (r.Num("up_mbs") ?? 0) * secs / 1000;
        }
        d.DownGb = Math.Round(d.DownGb, 2);
        d.UpGb = Math.Round(d.UpGb, 2);
        return d;
    }

    /// <summary>One day's perf file (.csv or, once compressed, .csv.gz), or null.</summary>
    public static string? PerfFile(string dir, DateTime day)
    {
        string csv = Path.Combine(dir, $"perf-{day:yyyy-MM-dd}.csv");
        return File.Exists(csv) ? csv : File.Exists(csv + ".gz") ? csv + ".gz" : null;
    }

    // ---------- compression and cleanup ----------

    /// <summary>Files that are always kept as they are: small, read often, or still being written.</summary>
    private static readonly string[] KeepAsIs = ["sessions.csv", "daily.csv", "disks.csv", "hardware.json", "state.json", "open.json", "README.txt"];

    public sealed record CleanupResult(int Compressed, int Deleted, long BytesBefore, long BytesAfter);

    /// <summary>
    /// Compresses finished CSV files older than CompressAfterDays (gzip, about a sixth of the size; the Insights tab
    /// and any CSV tool that reads .gz still read them) and deletes per-second/minute rows and frame times past their
    /// keep times. Summaries, sessions, events, batteries, disks and the hardware list are never deleted here.
    /// </summary>
    public CleanupResult Cleanup(HistorySettings cfg)
    {
        // One at a time: "Clean up now" in the Insights tab can come while the daily upkeep cleans up.
        if (Interlocked.Exchange(ref _cleaning, 1) == 1) return new(0, 0, 0, 0);
        try { return CleanupNow(cfg); }
        finally { Volatile.Write(ref _cleaning, 0); }
    }

    private CleanupResult CleanupNow(HistorySettings cfg)
    {
        Flush();
        long before = Usage().Bytes;
        int compressed = 0, deleted = 0;
        var now = DateTime.Now;
        // Still being written: today's perf file, this month's events and batteries, the game session's frame times.
        // Files with rows waiting (or that couldn't be written) are checked again just before each change (Retire).
        var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { $"perf-{now:yyyy-MM-dd}.csv", $"events-{now:yyyy-MM}.csv", $"batteries-{now:yyyy-MM}.csv" };
        lock (_gate) if (_session?.FrameFile is string frameFile) current.Add(frameFile);
        if (!System.IO.Directory.Exists(Directory)) return new(0, 0, 0, 0);
        // (.gone files before the .gz.tmp ones they need to be judged by.)
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "*", SearchOption.AllDirectories).OrderBy(p => p.EndsWith(".gone", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList())
        {
            try
            {
                string name = Path.GetFileName(path);
                if (KeepAsIs.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                if (name.EndsWith(".gz.tmp", StringComparison.OrdinalIgnoreCase)) { File.Delete(path); continue; } // a compression cut short
                if (name.EndsWith(".gone", StringComparison.OrdinalIgnoreCase))
                {
                    // Cut short in Retire. With a .gz.tmp still there (finished before the .gone was made), its rows
                    // aren't in the .gz yet: do the rest.
                    string compressing = path[..^5] + ".gz.tmp";
                    if (File.Exists(compressing)) File.Move(compressing, path[..^5] + ".gz", overwrite: true);
                    File.Delete(path);
                    continue;
                }
                string file = Path.GetRelativePath(Directory, path);
                if (current.Contains(file)) continue;
                bool frames = path.Contains(Path.DirectorySeparatorChar + "frametimes" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                var age = now - (NamedEnd(name, frames) ?? File.GetLastWriteTime(path));
                bool perf = name.StartsWith("perf-", StringComparison.OrdinalIgnoreCase);
                bool csv = name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
                int keep = frames ? cfg.KeepFrameTimesDays : perf ? cfg.KeepDetailDays : 0;
                if (keep > 0 && age > TimeSpan.FromDays(keep))
                {
                    if (!csv) File.Delete(path); // a .gz: nothing writes to it
                    else if (!Retire(file, path, null, new FileInfo(path).Length)) continue;
                    deleted++;
                    continue;
                }
                if (cfg.CompressAfterDays > 0 && csv && age > TimeSpan.FromDays(cfg.CompressAfterDays) && Compress(file, path))
                    compressed++;
            }
            catch (Exception ex) { Log.Warn($"History cleanup {path}: {ex.Message}"); }
        }
        return new(compressed, deleted, before, Usage().Bytes);
    }

    /// <summary>
    /// When the rows of a file named after its day or month end (perf-yyyy-MM-dd, a frame-time file's start day,
    /// events-yyyy-MM, batteries-yyyy-MM), or null. Its age counts from then: a repair that rewrites an old file
    /// doesn't make it new again.
    /// </summary>
    private static DateTime? NamedEnd(string name, bool frames)
    {
        if (name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) name = name[..^3];
        if (!name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) return null;
        name = name[..^4];
        const DateTimeStyles none = DateTimeStyles.None;
        var inv = CultureInfo.InvariantCulture;
        if (frames)
            return name.Length >= 10 && DateTime.TryParseExact(name[..10], "yyyy-MM-dd", inv, none, out var start) ? start.AddDays(1) : null;
        if (name.StartsWith("perf-", StringComparison.OrdinalIgnoreCase) && DateTime.TryParseExact(name[5..], "yyyy-MM-dd", inv, none, out var day))
            return day.AddDays(1);
        foreach (var prefix in new[] { "events-", "batteries-" })
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && DateTime.TryParseExact(name[prefix.Length..], "yyyy-MM", inv, none, out var month))
                return month.AddMonths(1);
        return null;
    }

    /// <summary>
    /// Compresses a CSV file crash-safely: the old .gz (if any) and the new rows as one more gzip member go to .gz.tmp,
    /// which is on the disk before it replaces the .gz; only then is the .csv deleted (Retire). False if rows came in
    /// meanwhile (it's tried again next time).
    /// </summary>
    private bool Compress(string file, string path)
    {
        string gz = path + ".gz", tmp = gz + ".tmp";
        var written = File.GetLastWriteTime(path);
        long length;
        try
        {
            using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                // A second gzip member after the old ones: readers see one continuous file.
                if (File.Exists(gz))
                    using (var old = File.OpenRead(gz)) old.CopyTo(dst);
                using (var src = File.OpenRead(path))
                {
                    length = src.Length;
                    using var zip = new GZipStream(dst, CompressionLevel.SmallestSize, leaveOpen: true);
                    src.CopyTo(zip);
                }
                dst.Flush(flushToDisk: true);
            }
            File.SetLastWriteTime(tmp, written);
        }
        catch (Exception)
        {
            try { File.Delete(tmp); } catch (Exception) { }
            throw;
        }
        return Retire(file, path, tmp, length);
    }

    /// <summary>
    /// Deletes a CSV file (after moving its compressed copy tmp over the .gz, if given) unless rows are on their way to
    /// it: rows waiting, a flush in progress, rows that couldn't be written, or the file grown since it was read. Then
    /// forgets it, so a late row starts a new file with its header. Both locks (in the documented order: _writeGate
    /// inside _gate) make the check and the change one step; it's only a move and a delete.
    /// </summary>
    private bool Retire(string file, string path, string? tmp, long length)
    {
        lock (_gate)
            lock (_writeGate)
            {
                bool busy = (_pending.TryGetValue(file, out var sb) && sb.Length > 0) || _failing.Contains(file)
                            || Volatile.Read(ref _flushing) > 0 || new FileInfo(path).Length != length;
                if (busy)
                {
                    if (tmp is not null) File.Delete(tmp);
                    return false;
                }
                // Out of the way under another name first: if some program keeps the file from being deleted or renamed,
                // this fails before the .gz has its rows, which would otherwise be added again at every later try.
                string gone = path + ".gone";
                File.Move(path, gone, overwrite: true);
                if (tmp is not null)
                    try { File.Move(tmp, path + ".gz", overwrite: true); }
                    catch (Exception) { File.Move(gone, path); throw; }
                File.Delete(gone);
                _pending.Remove(file);
                return true;
            }
    }

    /// <summary>Everything recorded so far: bytes and files.</summary>
    public (long Bytes, int Files) Usage()
    {
        if (!System.IO.Directory.Exists(Directory)) return (0, 0);
        long bytes = 0; int files = 0;
        foreach (var f in new DirectoryInfo(Directory).EnumerateFiles("*", SearchOption.AllDirectories)) { bytes += f.Length; files++; }
        return (bytes, files);
    }

    /// <summary>
    /// Deletes the whole history (the folder's contents; the README comes back at the next start). Windows' reports are
    /// read from now on: without that, the next upkeep would take this for a first run and bring the last 30 days back.
    /// </summary>
    public void DeleteAll()
    {
        lock (_gate)
        {
            foreach (var sb in _pending.Values) sb.Clear();
            _minute = null;
            _battery.Clear();
        }
        lock (_writeGate)
        {
            if (!System.IO.Directory.Exists(Directory)) return;
            foreach (var f in System.IO.Directory.EnumerateFiles(Directory, "*", SearchOption.AllDirectories).ToList())
                try { File.Delete(f); } catch (Exception ex) { Log.Warn($"History delete {f}: {ex.Message}"); }
            foreach (var d in System.IO.Directory.EnumerateDirectories(Directory).ToList())
                try { System.IO.Directory.Delete(d, recursive: true); } catch (Exception) { }
            var now = DateTime.Now;
            _state = new State { EventsUntil = now, SecurityUntil = now, ScansUntil = now, SummarizedUntil = now.Date.AddDays(-1) };
            SaveState(_state);
        }
        Log.Info("History deleted");
    }

    // ---------- reading (Insights tab) ----------

    public sealed record SessionRow(DateTime Start, DateTime End, double Minutes, string Game, double? FpsAvg, double? FpsLow, double? Hitches,
        string LimitedBy, double? CpuTempMax, double? GpuTempMax, double? GpuPower);

    public static IEnumerable<SessionRow> ReadSessions(string dir)
    {
        foreach (var file in new[] { "sessions.csv.gz", "sessions.csv" })
            foreach (var r in Csv.Rows(Path.Combine(dir, file)))
                if (r.Time("start") is DateTime start)
                    yield return new SessionRow(start, r.Time("end") ?? start, r.Num("minutes") ?? 0, r.Str("game"), r.Num("fps_avg"),
                        r.Num("fps_1pct_low"), r.Num("hitches"), r.Str("limited_by"), r.Num("cpu_temp_max"), r.Num("gpu_temp_max"), r.Num("gpu_power_avg_w"));
    }

    public sealed record EventRow(DateTime Time, string Kind, string Text);

    /// <summary>Events from the monthly files that cover [since, now].</summary>
    public static IEnumerable<EventRow> ReadEvents(string dir, DateTime since) => ReadMonthly(dir, "events", since)
        .Select(r => (r, t: r.Time("time")))
        .Where(x => x.t >= since)
        .Select(x => new EventRow(x.t!.Value, x.r.Str("kind"), x.r.Str("text")));

    public sealed record BatteryRow(DateTime Time, string Device, int Percent, bool Charging);

    public static IEnumerable<BatteryRow> ReadBatteries(string dir, DateTime since) => ReadMonthly(dir, "batteries", since)
        .Select(r => (r, t: r.Time("time")))
        .Where(x => x.t >= since)
        .Select(x => new BatteryRow(x.t!.Value, x.r.Str("device"), (int)(x.r.Num("percent") ?? 0), x.r.Str("charging") == "1"));

    private static IEnumerable<Dictionary<string, string>> ReadMonthly(string dir, string prefix, DateTime since)
    {
        for (var m = new DateTime(since.Year, since.Month, 1); m <= DateTime.Today; m = m.AddMonths(1))
            foreach (var ext in new[] { ".csv.gz", ".csv" })
                foreach (var r in Csv.Rows(Path.Combine(dir, $"{prefix}-{m:yyyy-MM}{ext}")))
                    yield return r;
    }

    /// <summary>One point per minute (1-second game rows folded into their minute): averages and maxima.</summary>
    public sealed record MinutePoint(DateTime Time, double? Cpu, double? CpuTemp, double? Gpu, double? GpuTemp, double? Fps, bool Game);

    public static List<MinutePoint> ReadMinutes(string dir, DateTime since)
    {
        var points = new List<MinutePoint>();
        for (var day = since.Date; day <= DateTime.Today; day = day.AddDays(1))
        {
            if (PerfFile(dir, day) is not string file) continue;
            DateTime? cur = null;
            Stat cpu = new(), cpuT = new(), gpu = new(), gpuT = new(), fps = new();
            bool game = false;
            void Emit()
            {
                if (cur is DateTime c && c >= since) points.Add(new MinutePoint(c, cpu.Avg, cpuT.Max, gpu.Avg, gpuT.Max, fps.Avg, game));
                cpu = new(); cpuT = new(); gpu = new(); gpuT = new(); fps = new(); game = false;
            }
            foreach (var r in Csv.Rows(file))
            {
                if (r.Time("time") is not DateTime t) continue;
                var minute = new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0);
                if (minute != cur) { Emit(); cur = minute; }
                double secs = r.Num("seconds") ?? 1;
                cpu.Add(r.Num("cpu"), secs); cpuT.Add(r.Num("cpu_temp_max")); gpu.Add(r.Num("gpu"), secs); gpuT.Add(r.Num("gpu_temp_max"));
                fps.Add(r.Num("fps"), secs);
                game |= r.Str("game").Length > 0;
            }
            Emit();
        }
        return points;
    }

    public sealed record DailyRow(DateTime Date, double HoursOn, double GamingMinutes, int Sessions, double? CpuTempMax, double? GpuTempMax, double? FpsAvg);

    /// <summary>The daily summaries, plus today's so far.</summary>
    public static List<DailyRow> ReadDaily(string dir)
    {
        var rows = new List<DailyRow>();
        foreach (var file in new[] { "daily.csv.gz", "daily.csv" })
            foreach (var r in Csv.Rows(Path.Combine(dir, file)))
                if (r.Time("date") is DateTime d)
                    rows.Add(new DailyRow(d, r.Num("hours_on") ?? 0, r.Num("gaming_minutes") ?? 0, (int)(r.Num("sessions") ?? 0),
                        r.Num("cpu_temp_max"), r.Num("gpu_temp_max"), r.Num("fps_avg")));
        if (PerfFile(dir, DateTime.Today) is string today && rows.All(r => r.Date != DateTime.Today))
        {
            var s = SummarizeDay(today);
            int sessions = ReadSessions(dir).Count(x => x.Start.Date == DateTime.Today);
            rows.Add(new DailyRow(DateTime.Today, s.Seconds / 3600, s.GameSeconds / 60, sessions, s.CpuTempMax.Max, s.GpuTempMax.Max, s.Fps.Avg));
        }
        return rows.GroupBy(r => r.Date).Select(g => g.Last()).OrderBy(r => r.Date).ToList();
    }

    public static Dictionary<string, string> ReadHardware(string dir)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(dir, "hardware.json"))) ?? []; }
        catch (Exception) { return []; }
    }

    public static List<Dictionary<string, string>> ReadLatestDisks(string dir)
    {
        var rows = Csv.Rows(Path.Combine(dir, "disks.csv")).ToList();
        string last = rows.Count == 0 ? "" : rows[^1].Str("date");
        return rows.Where(r => r.Str("date") == last).ToList();
    }

    // ---------- stats ----------

    /// <summary>Running average (optionally weighted) and maximum of a value that may be missing.</summary>
    public sealed class Stat
    {
        private double _sum, _weight, _max = double.MinValue;
        public void Add(double? v, double weight = 1)
        {
            if (v is not double x || !double.IsFinite(x)) return;
            _sum += x * weight;
            _weight += weight;
            if (x > _max) _max = x;
        }
        public double? Avg => Mean(1);
        public double? Mean(int decimals) => _weight > 0 ? Math.Round(_sum / _weight, decimals) : null;
        public double? Max => _weight > 0 ? _max : null;
    }

    /// <summary>One row's worth of samples: a second in games, a minute on the desktop.</summary>
    private sealed class Agg
    {
        public int Seconds;
        public readonly Stat Cpu = new(), CpuCore = new(), CpuTemp = new(), Gpu = new(), GpuTemp = new(), GpuPower = new(), GpuClock = new(),
            GpuMemClock = new(), GpuFan = new(), Ram = new(), Vram = new(), Fps = new(), FpsLow = new(), Down = new(), Up = new();
        private readonly Dictionary<string, int> _limits = [];

        public void Add(PcStatsInfo? s, double? down, double? up)
        {
            Seconds++;
            Down.Add(down);
            Up.Add(up);
            if (s is null) return;
            Cpu.Add(s.Cpu); CpuCore.Add(s.CpuCoreMax); CpuTemp.Add(s.CpuTemp);
            Gpu.Add(s.Gpu); GpuTemp.Add(s.GpuTemp); GpuPower.Add(s.GpuPowerW); GpuClock.Add(s.GpuClockMhz); GpuMemClock.Add(s.GpuMemClockMhz);
            GpuFan.Add(s.GpuFan); Ram.Add(s.RamUsedGb); Vram.Add(s.VramUsedGb); Fps.Add(s.Fps); FpsLow.Add(s.FpsLow);
            if (s.GpuLimit is string l) _limits[l] = _limits.GetValueOrDefault(l) + 1;
        }

        public string Row(DateTime time, string? game) => Csv.Line(time, Seconds, game,
            Cpu.Avg, Cpu.Max, CpuCore.Max, CpuTemp.Avg, CpuTemp.Max, Gpu.Avg, Gpu.Max, GpuTemp.Avg, GpuTemp.Max,
            GpuPower.Avg, GpuClock.Avg, GpuMemClock.Avg, GpuFan.Avg, _limits.Count == 0 ? null : _limits.MaxBy(kv => kv.Value).Key,
            Ram.Avg, Vram.Avg, Fps.Avg, FpsLow.Avg, Speed(Down), Speed(Up));

        /// <summary>
        /// MB/s to the thousandth: the day's total is added up from these rows, and at one decimal a steady 0.04 MB/s
        /// (3.5 GB a day) counted as nothing.
        /// </summary>
        private static string? Speed(Stat s) => s.Mean(3)?.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Windows is shutting down, restarting or signing out: it ends GearTray without a normal exit, so finish the minute
    /// and any game session and write everything now. Readings after this are ignored.
    /// </summary>
    public void SessionEnding() => Stop("GearTray stopped (Windows is shutting down or signing out)");

    public void Dispose() => Stop("GearTray stopped");

    private volatile bool _stopped;

    private void Stop(string why)
    {
        if (_stopped) return;
        _stopped = true;
        _upkeep?.Dispose();
        _upkeep = null;
        if (_busyOn) _busy.Finish();
        lock (_gate)
        {
            EndMinute();
            EndSession();
        }
        Note("gear", why);
        Flush();
        lock (_writeGate) // after any flush still writing it
            try { File.Delete(OpenPath); } catch (Exception) { } // a normal end: nothing to recover at the next start
    }

    private const string Readme = """
        GearTray history: what this PC did, for the Insights tab and for anyone (or any tool) analysing it later.
        All times are local. Numbers use a dot. Files ending in .gz are the same CSV compressed with gzip.

        perf-YYYY-MM-DD.csv     One row per second while a game runs (seconds = 1, game = its name), otherwise one row
                                per minute (seconds = how many 1-second readings it covers) with averages, and *_max
                                columns with the highest reading of that minute.
            cpu / cpu_max           total CPU load %
            cpu_core_max            load % of the busiest logical processor (a single-thread limit shows here)
            cpu_temp / _max         CPU temperature (Tctl) °C, through PawnIO
            gpu / gpu_max           GPU load %          gpu_temp / _max   GPU temperature °C
            gpu_power_w             GPU board power      gpu_clock_mhz / gpu_mem_clock_mhz   clocks
            gpu_fan                 GPU fan %            gpu_limit         what held the GPU clock back: power, thermal, idle
            ram_gb / vram_gb        memory in use (GiB)
            fps / fps_low           frames per second and the 1% low of the last 10 s (games only, DirectX)
            down_mbs / up_mbs       network MB/s (10^6 bytes)
        sessions.csv            One row per game session: length (time the PC was awake; sleep doesn't count), average
                                fps, 1% low over the whole session, hitches
                                (frames over 50 ms), what it was most likely limited by (GPU = GPU at 95%+, CPU = busiest
                                core at 90%+, cap = neither busy: a frame cap or v-sync), temperatures, power, memory.
        daily.csv               One row per day: hours on, gaming minutes, sessions, averages and maxima, network GB.
        events-YYYY-MM.csv      Things that happened: gear (GearTray start/stop), power (sleep, wake, displays, Windows
                                start/shut down), device (connected/disconnected), game (start/end), change (in the
                                hardware list, like a new driver or BIOS), setting (one of Windows' own settings changed
                                on GearTray's PC tab: what it was and is), and Windows' own reports: shutdown
                                (unexpected), crash (games and GearTray only), hardware (WHEA errors), driver, disk, update,
                                and security: what Microsoft Defender found (threat, severity, file) and did about it, files
                                restored from its quarantine, protection switched off, and files, folders or programs it
                                was told to skip (exclusions added or removed).
                                busy: what was busy, only when the PC was busy without a game (CPU over 20% or GPU over 30%
                                for 2 minutes or more) or a game stuttered (3 or more frames over 50 ms within 10 s): the
                                three busiest programs by name with their share of the whole CPU (and GPU), and in games
                                the game's own share; and memory nearly full (90% or more for 2 minutes or more) with
                                the three programs holding the most at its peak; uploading without a game (1 MB/s for
                                10 minutes or more: how much, and the busiest program on the CPU meanwhile); and the CPU
                                at 95 °C or the GPU at 85 °C for 2 minutes or more. background: Microsoft Defender's scans
                                of a minute or longer. startup (checked hourly): a program that now starts by itself, or
                                no longer does: Run keys, startup folders, the logon shell, scheduled tasks, services
                                and drivers that aren't disabled; the program's path (with arguments only
                                for script hosts like powershell.exe or rundll32.exe). The first check lists only counts.
        batteries-YYYY-MM.csv   Battery level of the mouse, headset, spare battery, controller and tablet, when it changes.
        disks.csv               Once a day per disk: size, free space, temperature, NVMe wear and spare, media errors,
                                power-on hours, unsafe shutdowns.
        hardware.json           The hardware list now (CPU, motherboard and BIOS version, memory modules and speed, GPU
                                and driver, monitors, disks, Windows build, peripherals and firmware). Changes go to events.
        frametimes/             Only if switched on: one file per game session, every frame's time in ms.
        state.json              GearTray's own bookkeeping.
        startup.json            The programs that started by themselves at the last check (to see what's new).
        open.json               Only while GearTray runs (updated every 30 s): if it's still there at the next start,
                                the run ended unexpectedly; the game session in progress is then kept from it.

        Never recorded: key presses, mouse or controller input, window titles, which programs you use (program names
        appear only in busy events, and only by name), music or video, the screen, sound, serial numbers, network
        addresses, the weather place.
        """;
}
