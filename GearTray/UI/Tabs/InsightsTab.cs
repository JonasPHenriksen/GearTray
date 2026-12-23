using System.Diagnostics;
using GearTray.Util;

namespace GearTray.UI.Tabs;

/// <summary>
/// What the PC has been doing, from GearTray's history: the last week at a glance, temperatures over time, game
/// sessions, batteries, problems Windows reported, the hardware list, and the settings for what is recorded and how
/// long it's kept. The files are only read while this tab is open.
/// </summary>
internal sealed class InsightsTab : SettingsTab
{
    private readonly StatTile _tGaming = new() { Caption = "Gaming" }, _tFps = new() { Caption = "Average FPS" },
        _tCpu = new() { Caption = "Hottest CPU" }, _tGpu = new() { Caption = "Hottest GPU" }, _tProblems = new() { Caption = "Problems" };
    private readonly ComboBox _range = Ui.Combo(new Item<int>("Last 24 hours", 1), new("Last 7 days", 7), new("Last 30 days", 30));
    private readonly LineChart _chart = new();
    private readonly TextTable _sessions = new(), _batteries = new(), _problems = new(), _pc = new(), _changes = new();

    private readonly CheckBox _enabled = new() { Text = "Keep a history of this PC", AutoSize = true };
    private readonly CheckBox _perf = Check("Performance: CPU, GPU, temperatures, memory and FPS (every second in games, every minute otherwise)");
    private readonly CheckBox _net = Check("Network speed");
    private readonly CheckBox _sessionsOn = Check("Game sessions");
    private readonly CheckBox _batteriesOn = Check("Battery levels (when they change)");
    private readonly CheckBox _eventsOn = Check("Devices connecting, sleep and wake, displays on and off, changes on the PC tab");
    private readonly CheckBox _hardwareOn = Check("Hardware list and disk health (once a day)");
    private readonly CheckBox _windowsOn = Check("Problems Windows reports: crashes, shutdowns, hardware and driver errors, Defender alerts (hourly)");
    private readonly CheckBox _framesOn = Check("Every frame's time in games, for finding stutter (about 4 MB per hour of play at 240 FPS)");
    private readonly CheckBox _busyOn = Check("What was busy: the busiest programs, only while the PC is busy without a game or a game stutters");
    private readonly TextTable _busyTable = new();
    private readonly CheckBox _startupOn = Check("New programs that start by themselves: Run keys, startup folders, tasks, services, drivers (hourly)");
    private readonly TextTable _startupTable = new();
    private readonly CheckBox _notifyOn = new() { Text = "Notify me when something looks wrong", AutoSize = true };
    private readonly CheckBox _nSecurity = Check("Defender: a threat it didn't deal with, its protection turned off, or something excluded from its scans");
    private readonly CheckBox _nStartup = Check("A new program set to start by itself (Windows' own left out)");
    private readonly CheckBox _nProblems = Check("A game crashed, Windows wasn't shut down cleanly, hardware, driver or disk errors, a disk nearly full or worn out");
    private readonly CheckBox _nBusy = Check("Busy without a game: GPU for 10 min, CPU for 30 min, uploading for 10 min, memory nearly full");
    private readonly CheckBox _nHot = Check("Running hot: the CPU at 95 °C or the GPU at 85 °C for 2 minutes");
    private readonly Label _cost = new() { AutoSize = true, MaximumSize = new Size(580, 0), Margin = new Padding(3, 4, 3, 4) };

    private readonly NumericUpDown _compress = new() { Minimum = 0, Maximum = 365, Width = 60 };
    private readonly NumericUpDown _keepDetail = new() { Minimum = 0, Maximum = 3650, Width = 60 };
    private readonly NumericUpDown _keepFrames = new() { Minimum = 0, Maximum = 365, Width = 60 };
    private readonly Label _usage = new() { AutoSize = true, MaximumSize = new Size(580, 0), Margin = new Padding(3, 4, 3, 4) };

    private sealed class FindingRow
    {
        public readonly Label Text = new() { AutoSize = true, MaximumSize = new Size(430, 0), Margin = new Padding(3, 10, 6, 3) };
        public readonly Button Go = Ui.Button("", (_, _) => { });
        public Control Line = null!;
        public string? Target;
    }
    private readonly FindingRow[] _findings = [.. Enumerable.Range(0, 8).Select(_ => new FindingRow())];
    private readonly Label _nothing;
    private readonly TextTable _compare = new();

    private DateTime _loadedAt;
    private bool _loading;
    private Snapshot? _data;

    private static CheckBox Check(string text) => new() { Text = text, AutoSize = true, MaximumSize = new Size(600, 0), Margin = new Padding(24, 2, 3, 2) };

    public InsightsTab(SettingsForm form, TrayContext tray) : base(form, tray, "insights", "Insights")
    {
        Info.Text = "What this PC has been doing, from GearTray's own history. Everything stays on this PC.";

        var standsOut = AddSection("standsout", "What stands out");
        foreach (var row in _findings)
        {
            row.Line = standsOut.Span(Section.Line(row.Text, row.Go));
            row.Go.Click += (_, _) => { if (row.Target is { } target) GoTo(target); };
        }
        _nothing = standsOut.Note("Looking…");

        var week = AddSection("week", "Last 7 days");
        var tiles = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        tiles.Controls.AddRange([_tGaming, _tFps, _tCpu, _tGpu, _tProblems]);
        foreach (var t in new[] { _tGaming, _tFps, _tCpu, _tGpu }) t.Width = 112;
        _tProblems.Width = 192;
        week.Span(tiles);

        var temps = AddSection("temps", "Temperatures");
        Ui.Select(_range, 1);
        _range.Width = 140;
        _range.SelectedIndexChanged += (_, _) => { if (_data is not null) _ = LoadHistory(force: true); };
        temps.Row("Show", _range);
        temps.Span(_chart);
        _chart.Data.Clear();

        var sessions = AddSection("sessions", "Game sessions");
        _sessions.Columns([136, 104, 70, 46, 54, 60, 76, 44, 44], "Game", "When", "Length", "FPS", "1% low", "Hitches", "Limited by", "CPU", "GPU");
        sessions.Span(_sessions);
        sessions.Note("FPS is the session's average; 1% low the frame rate of its slowest 1% of frames; hitches the frames that took " +
                      "over 50 ms. Limited by is a best guess from the loads: GPU (graphics card at 95%+), CPU (busiest core at 90%+) " +
                      "or cap (neither busy: a frame cap or v-sync). CPU and GPU are the highest temperatures in °C.");

        var compare = AddSection("compare", "Before and after a change");
        _compare.Columns([236, 112, 78, 74, 62, 72], "Changed", "Game", "FPS", "1% low", "GPU °C", "GPU W");
        _compare.EmptyText = "Nothing to compare yet.";
        compare.Span(_compare);
        compare.Note($"A game before and after a change on the PC tab, or a new graphics driver. It takes at least {Findings.MinSessions} sessions of {Findings.MinMinutes} minutes on " +
                     "each side, with no other change between them. The map, the game's own settings and its updates make a difference too, so a few percent say little.");

        var batteries = AddSection("batteries", "Batteries");
        _batteries.Columns([170, 110, 130, 220], "Device", "Now", "Used per day", "Last charged");
        batteries.Span(_batteries);

        var problems = AddSection("problems", "Problems Windows reported (last 30 days)");
        _problems.Columns([120, 510], "When", "What");
        _problems.EmptyText = "None. Crashes, blue screens, hardware and driver errors and threats Defender finds show here.";
        problems.Span(_problems);

        var busy = AddSection("busy", "What was busy (last 30 days)");
        _busyTable.Columns([120, 210, 300], "When", "What", "Busiest");
        _busyTable.EmptyText = "Nothing yet. The programs behind a busy PC, a stuttering game or full memory show here.";
        busy.Span(_busyTable);
        busy.Note("Program names only, and only at these moments; Defender's longer scans are listed too. Shares are of the whole " +
                  "CPU, as Task Manager shows them: one program using one of 16 threads fully is about 6%. Hitches are frames over 50 ms.");

        var pc = AddSection("pc", "This PC");
        _pc.Columns([170, 460]);
        _pc.EmptyText = "The hardware list is made a few minutes after GearTray starts, then once a day.";
        pc.Span(_pc);
        _changes.Columns([120, 510], "When", "Changed");
        _changes.EmptyText = "No changes seen yet (new drivers, BIOS updates and new hardware show here).";
        pc.Span(_changes);
        _startupTable.Columns([120, 510], "When", "Starting by itself");
        _startupTable.EmptyText = "Nothing checked yet. New programs set to start by themselves (how most malware stays on a PC) show here.";
        pc.Span(_startupTable);
        pc.Span(Ui.Button("Read the hardware list now", async (_, _) =>
        {
            Status("Reading the hardware list, disks and Windows' reports…");
            await Tray.History.Upkeep(force: true);
            await LoadHistory(force: true);
            Status("Hardware list updated.");
        }));

        var rec = AddSection("recording", "Recording");
        rec.Span(_enabled);
        foreach (var c in new[] { _perf, _net, _sessionsOn, _batteriesOn, _eventsOn, _hardwareOn, _windowsOn, _busyOn, _startupOn, _framesOn }) rec.Span(c);
        rec.Note("Never recorded: key presses, mouse or controller input, window titles, which programs you use (beyond what was busy, " +
                 "above), music or video, the screen, sound, serial numbers, network addresses or your weather place.");
        rec.Span(_cost);

        var notify = AddSection("notifications", "Notifications");
        notify.Span(_notifyOn);
        foreach (var c in new[] { _nSecurity, _nStartup, _nProblems, _nBusy, _nHot }) notify.Span(c);
        notify.Note("Each comes from its part of the recording above, so it needs that part switched on. Windows' reports, Defender and " +
                    "new programs are checked hourly; the rest as it happens. While you play, they wait until the game has ended. " +
                    "Click one to open this tab, or the PC tab for a program that can be switched off there.");
        notify.Span(Ui.Button("Show a test notification", (_, _) => Tray.TestAlert()));
        Bind();

        var storage = AddSection("storage", "Storage and cleanup");
        storage.Row("Compress files older than", Section.Line(_compress, Section.Caption("days (0 = never)")));
        storage.Row("Delete second and minute rows after", Section.Line(_keepDetail, Section.Caption("days (0 = keep them)")));
        storage.Row("Delete frame times after", Section.Line(_keepFrames, Section.Caption("days (0 = keep them)")));
        storage.Note("Compressed files take about a sixth of the space and are still read here. Game sessions, daily summaries, " +
                     "events, batteries, disks and the hardware list are small and kept until you delete them. Cleanup runs by itself once a day.");
        storage.Span(_usage);
        storage.Span(Section.Line(
            Ui.Button("Open folder", (_, _) => OpenFolder()),
            Ui.Button("Clean up now", async (_, _) => await CleanUp()),
            Ui.Button("Delete all history…", async (_, _) => await DeleteAll())));

        AddButton("Refresh", () => LoadHistory(force: true));
    }

    private void Bind()
    {
        var h = Tray.Settings.History;
        _enabled.Checked = h.Enabled;
        _perf.Checked = h.Performance; _net.Checked = h.Network; _sessionsOn.Checked = h.Sessions; _batteriesOn.Checked = h.Batteries;
        _eventsOn.Checked = h.Events; _hardwareOn.Checked = h.Hardware; _windowsOn.Checked = h.WindowsProblems; _framesOn.Checked = h.FrameTimes;
        _busyOn.Checked = h.BusyPrograms; _startupOn.Checked = h.Startup;
        _notifyOn.Checked = h.Notify; _nSecurity.Checked = h.NotifySecurity; _nStartup.Checked = h.NotifyStartup;
        _nProblems.Checked = h.NotifyProblems; _nBusy.Checked = h.NotifyBusy; _nHot.Checked = h.NotifyHot;
        _compress.Value = Math.Clamp(h.CompressAfterDays, 0, 365);
        _keepDetail.Value = Math.Clamp(h.KeepDetailDays, 0, 3650);
        _keepFrames.Value = Math.Clamp(h.KeepFrameTimesDays, 0, 365);
        EnableParts();

        _enabled.CheckedChanged += (_, _) => { h.Enabled = _enabled.Checked; Save(); Tray.ApplyHistory(); EnableParts(); UpdateCost(); };
        void On(CheckBox c, Action<bool> set) => c.CheckedChanged += (_, _) => { set(c.Checked); Save(); };
        On(_perf, v => h.Performance = v); On(_net, v => h.Network = v); On(_sessionsOn, v => h.Sessions = v); On(_batteriesOn, v => h.Batteries = v);
        On(_eventsOn, v => h.Events = v); On(_hardwareOn, v => h.Hardware = v); On(_windowsOn, v => h.WindowsProblems = v); On(_framesOn, v => h.FrameTimes = v);
        On(_busyOn, v => h.BusyPrograms = v); On(_startupOn, v => h.Startup = v);
        _notifyOn.CheckedChanged += (_, _) => { h.Notify = _notifyOn.Checked; Save(); EnableParts(); };
        On(_nSecurity, v => h.NotifySecurity = v); On(_nStartup, v => h.NotifyStartup = v); On(_nProblems, v => h.NotifyProblems = v);
        On(_nBusy, v => h.NotifyBusy = v); On(_nHot, v => h.NotifyHot = v);
        _compress.ValueChanged += (_, _) => { h.CompressAfterDays = (int)_compress.Value; Tray.SaveSettingsSoon(); };
        _keepDetail.ValueChanged += (_, _) => { h.KeepDetailDays = (int)_keepDetail.Value; Tray.SaveSettingsSoon(); };
        _keepFrames.ValueChanged += (_, _) => { h.KeepFrameTimesDays = (int)_keepFrames.Value; Tray.SaveSettingsSoon(); };
    }

    private void Save() => Tray.SaveSettings();

    private void EnableParts()
    {
        foreach (var c in new[] { _perf, _net, _sessionsOn, _batteriesOn, _eventsOn, _hardwareOn, _windowsOn, _busyOn, _startupOn, _framesOn }) c.Enabled = _enabled.Checked;
        _notifyOn.Enabled = _enabled.Checked;
        foreach (var c in new[] { _nSecurity, _nStartup, _nProblems, _nBusy, _nHot }) c.Enabled = _enabled.Checked && _notifyOn.Checked;
    }

    // ---------- loading ----------

    protected override Task LoadAsync() => Form.SelectedTabKey == Key ? LoadHistory(force: false) : Task.CompletedTask;

    public override void Activated() => _ = LoadHistory(force: false);

    private sealed class Snapshot
    {
        public int Days;
        public List<History.SessionRow> Sessions = [];
        public List<History.EventRow> Events = [];
        public List<History.BatteryRow> Batteries = [];
        public List<History.MinutePoint> Minutes = [];
        public List<History.DailyRow> Daily = [];
        public Dictionary<string, string> Hardware = [];
        public List<Dictionary<string, string>> Disks = [];
        public (long Bytes, int Files) Usage;
        public long TodayBytes;
        public List<Finding> Findings = [];
        public List<string> NotLookedAt = [];
        public List<Findings.Comparison> Compared = [];
    }

    private async Task LoadHistory(bool force)
    {
        if (_loading) { _again |= force; return; } // e.g. another range chosen meanwhile: once more after this
        if (!force && DateTime.Now - _loadedAt < TimeSpan.FromSeconds(20)) return;
        _loading = true;
        try
        {
            string dir = Tray.History.Directory;
            int days = Ui.Value<int>(_range);
            var history = Tray.History;
            var firmware = Tray.Settings.Firmware;
            var data = await Task.Run(() =>
            {
                var now = DateTime.Now;
                var s = new Snapshot { Days = days };
                s.Sessions = History.ReadSessions(dir).OrderByDescending(x => x.Start).ToList();
                s.Events = History.ReadEvents(dir, now.AddDays(-180)).ToList();
                s.Batteries = History.ReadBatteries(dir, now.AddDays(-14)).ToList();
                s.Daily = History.ReadDaily(dir);
                if (days <= 7) s.Minutes = History.ReadMinutes(dir, now.AddDays(-days));
                s.Hardware = History.ReadHardware(dir);
                s.Disks = History.ReadLatestDisks(dir);
                s.Usage = history.Usage();
                s.Findings = LookNow(now, s.Events, s.NotLookedAt);
                s.Findings.AddRange(FirmwareCheck.News(firmware, FirmwareCheck.Motherboard()?.Bios, now));
                s.Compared = GearTray.Util.Findings.Compare(s.Events, s.Sessions);
                try
                {
                    s.TodayBytes = new DirectoryInfo(dir).Exists
                        ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.LastWriteTime >= DateTime.Today && f.CreationTime >= DateTime.Today).Sum(f => f.Length)
                        : 0;
                }
                catch (Exception) { }
                return s;
            });
            _data = data;
            _loadedAt = DateTime.Now;
            Show(data);
        }
        catch (Exception ex) { Log.Error("Loading the history", ex); }
        finally { _loading = false; }
        if (!_again) return;
        _again = false;
        if (!_range.IsDisposed) await LoadHistory(force: true);
    }

    private bool _again;

    /// <summary>What stands out, from the history and the PC as it is right now. A part that can't be read is left out.</summary>
    private static List<Finding> LookNow(DateTime now, IReadOnlyList<History.EventRow> events, List<string> notLookedAt)
    {
        List<T> Try<T>(string what, Func<List<T>> read)
        {
            try { return read(); }
            catch (Exception ex) { Log.Warn($"What stands out, {what}: {ex.Message}"); notLookedAt.Add(what); return []; }
        }
        return GearTray.Util.Findings.Look(now, Try("screens", Displays.Screens),
            Try("startup programs", () => StartupSwitch.List().Select(s => new StartingProgram(s.EventName, s.Title, s.Read() == "on")).ToList()),
            Try("disks", () => DiskHealth.Warnings(DiskHealth.Read(), [])), events,
            Try("recording", () => new List<bool> { RegistrySwitch.BackgroundRecording.Read() == "on" }).Contains(true));
    }

    private void ShowFindings(Snapshot d)
    {
        for (int i = 0; i < _findings.Length; i++)
        {
            var row = _findings[i];
            row.Line.Visible = i < d.Findings.Count;
            if (i >= d.Findings.Count) continue;
            var f = d.Findings[i];
            row.Text.Text = f.Text;
            row.Target = f.Target;
            row.Go.Text = f.Button ?? "";
            row.Go.Visible = f.Button is not null;
        }
        _nothing.Visible = d.Findings.Count is 0 || d.Findings.Count > _findings.Length;
        _nothing.Text = d.Findings.Count == 0 ? "Nothing right now." + (d.NotLookedAt.Count > 0 ? $" ({string.Join(" and ", d.NotLookedAt)} couldn't be looked at.)" : "") : $"… and {d.Findings.Count - _findings.Length} more.";
        _compare.SetRows([.. d.Compared.Take(8).Select(c => new[]
        {
            $"{c.Time:d MMM}: {c.Change}", c.Game, $"{c.Before.Fps:0} → {c.After.Fps:0}",
            Both(c.Before.Low, c.After.Low), Both(c.Before.GpuTemp, c.After.GpuTemp), Both(c.Before.GpuPower, c.After.GpuPower),
        })]);

        static string Both(double? a, double? b) => a is null || b is null ? "–" : $"{a:0} → {b:0}";
    }

    private void GoTo(string target)
    {
        if (!target.StartsWith("ms-settings:", StringComparison.Ordinal)) { Form.SelectTab(target); return; }
        try { ShellOpen.Open(target); }
        catch (Exception ex) { Log.Warn($"Couldn't open {target}: {ex.Message}"); Status("Windows' Settings couldn't be opened: " + ex.Message); }
    }

    private void Show(Snapshot d)
    {
        var now = DateTime.Now;
        var weekAgo = now.AddDays(-7);

        // Last 7 days
        var week = d.Sessions.Where(s => s.Start >= weekAgo).ToList();
        double minutes = week.Sum(s => s.Minutes);
        _tGaming.Value = minutes < 60 ? $"{minutes:0} min" : $"{minutes / 60:0.#} h";
        _tGaming.Sub = week.Count == 1 ? "1 session" : $"{week.Count} sessions";
        var withFps = week.Where(s => s.FpsAvg is not null && s.Minutes > 0).ToList();
        double w = withFps.Sum(s => s.Minutes);
        _tFps.Value = w > 0 ? $"{withFps.Sum(s => s.FpsAvg!.Value * s.Minutes) / w:0}" : "–";
        var lows = withFps.Where(s => s.FpsLow is not null).ToList();
        _tFps.Sub = lows.Count > 0 ? $"1% low {lows.Sum(s => s.FpsLow!.Value * s.Minutes) / lows.Sum(s => s.Minutes):0}" : "";
        var days = d.Daily.Where(x => x.Date >= weekAgo.Date).ToList();
        Hottest(_tCpu, days.Select(x => x.CpuTempMax).Max(), 90);
        Hottest(_tGpu, days.Select(x => x.GpuTempMax).Max(), 83);
        var bad = d.Events.Where(e => e.Time >= weekAgo && IsProblem(e)).ToList();
        _tProblems.Value = bad.Count.ToString();
        _tProblems.ValueColor = bad.Count > 0 ? InsightColors.Warn : InsightColors.Good;
        int security = bad.Count(e => e.Kind == "security"), crashes = bad.Count(e => e.Kind == "crash"), shutdowns = bad.Count(e => e.Kind == "shutdown");
        int other = bad.Count - security - crashes - shutdowns;
        var what = new List<string>();
        if (security > 0)
        {
            // Defender first, the rest only as a count: the tile has room for one kind spelled out.
            what.Add(security == 1 ? "1 Defender alert" : $"{security} Defender alerts");
            (other, crashes, shutdowns) = (bad.Count - security, 0, 0);
        }
        if (crashes > 0) what.Add(crashes == 1 ? "1 crash" : $"{crashes} crashes");
        if (shutdowns > 0) what.Add(shutdowns == 1 ? "1 shutdown" : $"{shutdowns} shutdowns");
        if (other > 0) what.Add(what.Count == 0 ? $"{other} other" : $"+{other}");
        _tProblems.Sub = bad.Count == 0 ? "none reported" : string.Join(", ", what);
        foreach (var t in new[] { _tGaming, _tFps, _tCpu, _tGpu, _tProblems }) t.Invalidate();

        ShowFindings(d);
        ShowChart(d, now);
        ShowSessions(d);
        ShowBatteries(d, now);

        var problems = d.Events.Where(e => e.Time >= now.AddDays(-30) && IsProblem(e)).OrderByDescending(e => e.Time).Take(8).ToList();
        _problems.SetRows(problems.Select(e => new[] { When(e.Time), e.Text }).ToList());
        for (int i = 0; i < problems.Count; i++) if (problems[i].Kind is "shutdown" or "crash" or "hardware" or "security") _problems.Tint(i, 1, InsightColors.Warn);

        var busy = d.Events.Where(e => e.Time >= now.AddDays(-30) && e.Kind is "busy" or "background").OrderByDescending(e => e.Time).Take(10).ToList();
        _busyTable.SetRows(busy.Select(e => BusyWatch.Columns(e.Text) is var (what, top) ? new[] { When(e.Time), what, top } : []).ToList());

        ShowPc(d);
        var changes = d.Events.Where(e => e.Kind == "change").OrderByDescending(e => e.Time).Take(6).ToList();
        _changes.SetRows(changes.Select(e => new[] { When(e.Time), e.Text }).ToList());
        var startup = d.Events.Where(e => e.Kind == "startup").OrderByDescending(e => e.Time).Take(6).ToList();
        _startupTable.SetRows(startup.Select(e => new[] { When(e.Time), e.Text
            .Replace("Starts by itself now: the ", "New: ", StringComparison.Ordinal)
            .Replace("No longer starts by itself: the ", "Gone: ", StringComparison.Ordinal)
            .Replace("Programs that start by themselves, listed for the first time: ", "First list: ", StringComparison.Ordinal) }).ToList());

        UpdateCost(d);
        _usage.Text = $"Uses {d.Usage.Bytes / 1e6:0.0} MB in {d.Usage.Files} files: {Tray.History.Directory}";
    }

    private static void Hottest(StatTile t, double? c, double hot)
    {
        t.Value = c is double v ? $"{v:0} °C" : "–";
        t.ValueColor = c >= hot ? InsightColors.Warn : null;
        t.Sub = c is null ? "" : c >= hot ? "running hot" : "fine";
    }

    /// <summary>What counts as a problem: Windows' error reports, and Defender's alerts (not an exclusion being removed).</summary>
    private static bool IsProblem(History.EventRow e) =>
        e.Kind is "crash" or "shutdown" or "hardware" or "driver" or "disk" || (e.Kind == "security" && WindowsProblems.IsSecurityAlert(e.Text));

    private void ShowChart(Snapshot d, DateTime now)
    {
        _chart.Data.Clear();
        _chart.Shaded.Clear();
        _chart.To = now;
        _chart.From = now.AddDays(-d.Days);
        _chart.ShadedName = d.Days <= 7 ? "game running" : "";
        if (d.Days == 1)
        {
            _chart.MaxGap = TimeSpan.FromMinutes(5);
            Add("CPU", InsightColors.Cpu, d.Minutes.Where(p => p.CpuTemp is not null).Select(p => (p.Time, p.CpuTemp!.Value)));
            Add("GPU", InsightColors.Gpu, d.Minutes.Where(p => p.GpuTemp is not null).Select(p => (p.Time, p.GpuTemp!.Value)));
            Shade(d.Minutes.Where(p => p.Game).Select(p => p.Time), TimeSpan.FromMinutes(1));
        }
        else if (d.Days <= 7)
        {
            _chart.MaxGap = TimeSpan.FromHours(2);
            var hours = d.Minutes.GroupBy(p => new DateTime(p.Time.Year, p.Time.Month, p.Time.Day, p.Time.Hour, 0, 0)).OrderBy(g => g.Key).ToList();
            Add("CPU", InsightColors.Cpu, hours.Where(g => g.Any(p => p.CpuTemp is not null)).Select(g => (g.Key.AddMinutes(30), g.Max(p => p.CpuTemp ?? 0))));
            Add("GPU", InsightColors.Gpu, hours.Where(g => g.Any(p => p.GpuTemp is not null)).Select(g => (g.Key.AddMinutes(30), g.Max(p => p.GpuTemp ?? 0))));
            Shade(hours.Where(g => g.Any(p => p.Game)).Select(g => g.Key), TimeSpan.FromHours(1));
        }
        else
        {
            _chart.MaxGap = TimeSpan.FromDays(2);
            Add("CPU", InsightColors.Cpu, d.Daily.Where(x => x.CpuTempMax is not null).Select(x => (x.Date.AddHours(12), x.CpuTempMax!.Value)));
            Add("GPU", InsightColors.Gpu, d.Daily.Where(x => x.GpuTempMax is not null).Select(x => (x.Date.AddHours(12), x.GpuTempMax!.Value)));
        }
        _chart.EmptyText = Tray.Settings.History.Enabled ? "Nothing recorded for this time yet." : "Recording is off (see Recording below).";
        _chart.Invalidate();

        void Add(string name, Color color, IEnumerable<(DateTime, double)> points)
        {
            var list = points.ToList();
            _chart.Data.Add(new LineChart.Series(d.Days == 1 ? $"{name} °C" : $"{name} °C, highest per {(d.Days <= 7 ? "hour" : "day")}", color, list));
        }
        void Shade(IEnumerable<DateTime> starts, TimeSpan each)
        {
            DateTime? a = null, b = null;
            foreach (var t in starts.OrderBy(t => t))
            {
                if (b is DateTime end && t <= end.AddMinutes(1)) { b = t + each; continue; }
                if (a is DateTime s0 && b is DateTime e0) _chart.Shaded.Add((s0, e0));
                a = t; b = t + each;
            }
            if (a is DateTime s1 && b is DateTime e1) _chart.Shaded.Add((s1, e1));
        }
    }

    private void ShowSessions(Snapshot d)
    {
        var rows = d.Sessions.Take(8).ToList();
        _sessions.SetRows(rows.Select(s => new[]
        {
            s.Game, When(s.Start), Short(TimeSpan.FromMinutes(s.Minutes)), N(s.FpsAvg), N(s.FpsLow), N(s.Hitches),
            s.LimitedBy.Length > 0 ? s.LimitedBy : "–", N(s.CpuTempMax), N(s.GpuTempMax),
        }).ToList());
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].CpuTempMax >= 90) _sessions.Tint(i, 7, InsightColors.Warn);
            if (rows[i].GpuTempMax >= 83) _sessions.Tint(i, 8, InsightColors.Warn);
        }
        _sessions.EmptyText = "No game sessions yet. They show here once a game has run for half a minute or more.";
    }

    private void ShowBatteries(Snapshot d, DateTime now)
    {
        var rows = new List<string[]>();
        foreach (var g in d.Batteries.GroupBy(b => b.Device).OrderBy(g => g.Key))
        {
            var list = g.OrderBy(b => b.Time).ToList();
            var last = list[^1];
            bool spare = g.Key.StartsWith("Spare", StringComparison.Ordinal);
            string nowText = $"{last.Percent}%{(last.Charging ? ", charging" : "")}";
            string perDay = "–", charged = "–";
            if (!spare)
            {
                double drop = 0;
                for (int i = 1; i < list.Count; i++)
                    if (!list[i].Charging && !list[i - 1].Charging && list[i].Percent < list[i - 1].Percent) drop += list[i - 1].Percent - list[i].Percent;
                double span = (list[^1].Time - list[0].Time).TotalDays;
                if (span >= 1) perDay = $"about {drop / span:0}%";
                int lastCharge = list.FindLastIndex(b => b.Charging);
                if (lastCharge >= 0)
                {
                    int first = lastCharge;
                    while (first > 0 && list[first - 1].Charging) first--;
                    int peak = list.Skip(first).Max(b => b.Percent);
                    charged = last.Charging ? "charging now" : $"{When(list[lastCharge].Time)} (to {peak}%)";
                }
            }
            rows.Add([g.Key, nowText, perDay, charged]);
        }
        _batteries.EmptyText = "No battery readings yet.";
        _batteries.SetRows(rows);
    }

    private void ShowPc(Snapshot d)
    {
        string[] order = ["Windows", "CPU", "Motherboard", "BIOS", "Memory", "Memory modules", "GPU", "GPU driver", "GPU BIOS", "GPU PCIe lanes", "Monitors"];
        var rows = new List<string[]>();
        var warn = new List<int>();
        foreach (var k in order) if (d.Hardware.TryGetValue(k, out var v)) rows.Add([k, v]);
        foreach (var (k, v) in d.Hardware.Where(kv => kv.Key.StartsWith("Disk: ", StringComparison.Ordinal)).OrderBy(kv => kv.Key))
        {
            string name = k[6..];
            rows.Add([name, v]);
            var disk = d.Disks.FirstOrDefault(r => r.Str("disk") == name);
            if (disk is null) continue;
            var parts = new List<string>();
            if (disk.Num("temp_c") is double t) parts.Add($"{t:0} °C");
            if (disk.Num("wear_pct") is double wear) parts.Add($"{wear:0}% worn");
            if (disk.Num("spare_pct") is double sp) parts.Add($"spare {sp:0}%");
            if (disk.Num("media_errors") is double me) parts.Add(me == 0 ? "no media errors" : me == 1 ? "1 media error" : $"{me:0} media errors");
            if (disk.Num("power_on_hours") is double hrs) parts.Add($"{hrs:N0} h powered on");
            if (disk.Num("free_gb") is double free) parts.Add($"{free:N0} GB free");
            if (parts.Count == 0) continue;
            rows.Add(["    health", string.Join(" · ", parts)]);
            if (disk.Num("wear_pct") >= 80 || disk.Num("media_errors") > 0 || disk.Num("temp_c") >= 70) warn.Add(rows.Count - 1);
        }
        foreach (var (k, v) in d.Hardware.Where(kv => kv.Key.StartsWith("Device: ", StringComparison.Ordinal)).OrderBy(kv => kv.Key))
            rows.Add([k[8..], v]);
        _pc.SetRows(rows);
        foreach (var i in warn) _pc.Tint(i, 1, InsightColors.Warn);
    }

    private void UpdateCost(Snapshot? d = null)
    {
        if (!Tray.Settings.History.Enabled) { _cost.Text = "Recording is off: nothing is read or written for the history."; return; }
        double ms = Tray.Sampler.AverageTickMs;
        string today = d is null ? "" : $" {d.TodayBytes / 1e6:0.0} MB of new files today.";
        string whole = Tray.Sampler.ProcessCpuPercent is double p ? $" GearTray as a whole used {p:0.00}% of the CPU over the last half minute (as Task Manager counts it)." : "";
        _cost.Text = (ms > 0 ? $"Cost: one reading a second takes {ms:0.00} ms ({ms / 10:0.000}% of one CPU thread); " : "Cost: ") +
                     $"rows are written to disk every 30 seconds.{today}{whole}";
    }

    /// <summary>Diagnostics (--screenshot): the temperature chart over 7 and 30 days as well.</summary>
    internal async Task CaptureChartsAsync(string dir)
    {
        foreach (int days in new[] { 7, 30 })
        {
            Ui.Select(_range, days);
            while (_loading) await Task.Delay(50);
            await LoadHistory(force: true);
            var section = Sections.First(s => s.Id == "insights.temps");
            using var bmp = new Bitmap(section.Width, section.Height);
            section.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
            bmp.Save(Path.Combine(dir, $"section-insights.temps-{days}.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        Ui.Select(_range, 1);
    }

    // ---------- buttons ----------

    private void OpenFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Tray.History.Directory);
            ShellOpen.Open(Tray.History.Directory);
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't open {Tray.History.Directory}: {ex.Message}");
            try { Clipboard.SetText(Tray.History.Directory); } catch (System.Runtime.InteropServices.ExternalException) { }
            Status($"Couldn't open it with your normal rights. The path is copied: {Tray.History.Directory}");
        }
    }

    private async Task CleanUp()
    {
        Status("Cleaning up the history…");
        var cfg = Tray.Settings.History;
        var r = await Task.Run(() => Tray.History.Cleanup(cfg));
        Status($"Compressed {r.Compressed} and deleted {r.Deleted} file(s): {r.BytesBefore / 1e6:0.0} MB → {r.BytesAfter / 1e6:0.0} MB.");
        await LoadHistory(force: true);
    }

    private async Task DeleteAll()
    {
        if (MessageBox.Show(Page.FindForm(), "Delete everything GearTray has recorded about this PC? This can't be undone.\n\n" +
                "Recording carries on afterwards if it's switched on.", "Delete all history",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        await Task.Run(Tray.History.DeleteAll);
        Status("The history was deleted.");
        await LoadHistory(force: true);
    }

    // ---------- text ----------

    private static string N(double? v) => v is double x ? $"{x:0}" : "–";

    private static string Short(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} m" : $"{Math.Max(1, (int)Math.Round(t.TotalMinutes))} m";

    public static string When(DateTime t)
    {
        var today = DateTime.Today;
        if (t.Date == today) return $"Today {t:HH:mm}";
        if (t.Date == today.AddDays(-1)) return $"Yesterday {t:HH:mm}";
        if (t > today.AddDays(-6)) return t.ToString("ddd HH:mm");
        return t.ToString(t.Year == today.Year ? "d MMM HH:mm" : "d MMM yyyy");
    }
}
