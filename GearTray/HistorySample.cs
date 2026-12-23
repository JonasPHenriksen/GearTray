using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using GearTray.Input;
using GearTray.Util;

namespace GearTray;

/// <summary>
/// Diagnostics for the history: --history-sample DIR writes made-up but realistic history files (for previewing the
/// Insights tab with --screenshot OUT --history DIR); --history-bench SECONDS measures what recording costs.
/// </summary>
internal static class HistorySample
{
    private static readonly string[] Games = ["ELDEN RING", "Counter-Strike 2", "Cyberpunk 2077", "Forza Horizon 5"];

    /// <summary>Left in a folder this wrote: only such a folder (or a new or empty one) is cleared for a new sample.</summary>
    private const string SampleMarker = "geartray-sample.txt";

    /// <summary>False (and why on the console) when DIR holds other files: a mistyped folder must not be emptied.</summary>
    public static bool Write(string dir)
    {
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
        {
            if (!File.Exists(Path.Combine(dir, SampleMarker)))
            {
                Console.WriteLine($"{dir} isn't empty and holds no earlier sample ({SampleMarker}): nothing written. Use a new or empty folder.");
                return false;
            }
            // An earlier sample: its files go. Not through links or junctions, which could lead anywhere.
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var f in Directory.EnumerateFiles(dir, "*", options).ToList()) File.Delete(f);
        }
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, SampleMarker), "Made-up history written by GearTray --history-sample. The next --history-sample into this folder replaces everything in it.\r\n");
        var rnd = new Random(7);
        var now = DateTime.Now;
        var sessions = new List<string>();
        var daily = new List<string>();
        var perfDays = new Dictionary<DateTime, List<string>>();

        // 30 days: the PC on in the afternoon and evening, a game most evenings.
        for (int back = 30; back >= 0; back--)
        {
            var day = DateTime.Today.AddDays(-back);
            var on = back == 0 ? now.AddHours(-4.5) : day.AddHours(14 + rnd.Next(0, 3));
            var off = back == 0 ? now : day.AddHours(23).AddMinutes(rnd.Next(0, 50));
            DateTime? gameStart = rnd.NextDouble() < 0.75 || back <= 1 ? day.AddHours(19).AddMinutes(rnd.Next(0, 90)) : null;
            if (back == 0) gameStart = now.AddHours(-3.2);
            var gameEnd = gameStart?.AddMinutes(back == 0 ? 75 : rnd.Next(40, 190));
            string game = Games[(back + 1) % Games.Length];
            int baseFps = game switch { "Counter-Strike 2" => 390, "Cyberpunk 2077" => 118, "ELDEN RING" => 59, _ => 141 };
            bool hot = back is 3 or 4; // a couple of hot days in the sample, to show the warning colours
            var rows = new List<string>();
            var s = new SessionAcc();
            for (var t = on; t < off; )
            {
                bool inGame = gameStart is DateTime gs && t >= gs && t < gameEnd;
                if (inGame && back <= 7)
                {
                    double cpuT = 68 + rnd.NextDouble() * 9 + (hot ? 11 : 0), gpuT = 61 + rnd.NextDouble() * 8 + (hot ? 12 : 0);
                    int gpu = game == "ELDEN RING" ? 55 + rnd.Next(10) : 93 + rnd.Next(7);
                    int core = game == "Counter-Strike 2" ? 88 + rnd.Next(12) : 55 + rnd.Next(25);
                    int fps = Math.Max(5, baseFps + rnd.Next(-8, 8) - (rnd.NextDouble() < 0.002 ? baseFps / 2 : 0));
                    rows.Add(Csv.Line(t, 1, game, 22 + rnd.Next(14), null, core, cpuT, cpuT, gpu, gpu, gpuT, gpuT, 210 + rnd.Next(110), 2610, 15001,
                        38 + rnd.Next(8), gpu > 90 ? "power" : null, 18.4 + rnd.NextDouble(), 7.9, fps, (int)(fps * 0.72), 0.2, 0.05));
                    s.Add(cpuT, gpuT, fps, gpu, core);
                    t = t.AddSeconds(1);
                }
                else
                {
                    double cpuT = 44 + rnd.NextDouble() * 8, gpuT = 34 + rnd.NextDouble() * 6;
                    if (inGame) { cpuT += 26 + (hot ? 11 : 0); gpuT += 28 + (hot ? 12 : 0); }
                    rows.Add(Csv.Line(t, 60, inGame ? game : null, 4 + rnd.Next(6), 15 + rnd.Next(20), 30 + rnd.Next(40), cpuT, cpuT + 4, 3 + rnd.Next(5),
                        12, gpuT, gpuT + 2, 28 + rnd.Next(6), 210, 405, 0, "idle", 14.2, 1.6, null, null, rnd.NextDouble() * 2, 0.1));
                    if (inGame) s.Add(cpuT + 4, gpuT + 2, baseFps, 95, 60);
                    t = t.AddMinutes(1);
                }
            }
            perfDays[day] = rows;
            if (gameStart is DateTime start && gameEnd is DateTime end && end <= now)
            {
                string limited = game switch { "ELDEN RING" => "cap 97%", "Counter-Strike 2" => "CPU 64%", _ => "GPU 88%" };
                sessions.Add(Csv.Line(start, end, Math.Round((end - start).TotalMinutes, 1), game, (double)baseFps, (int)(baseFps * 0.74),
                    game == "Cyberpunk 2077" ? 4 : rnd.Next(0, 2), limited, 27.5, s.Core, s.Cpu, s.Gpu, s.GpuT, 268.0, 9.4, 21.3));
            }
            if (back > 0)
                daily.Add(Csv.Line(day.ToString("yyyy-MM-dd"), Math.Round((off - on).TotalHours, 2), gameStart is null ? 0 : Math.Round((gameEnd!.Value - gameStart.Value).TotalMinutes),
                    gameStart is null ? 0 : 1, 9.5, s.Cpu ?? 53 + rnd.Next(4), 6.1, s.GpuT ?? 42 + rnd.Next(4), 61.0, s.Fps, Math.Round(rnd.NextDouble() * 9, 2), 0.4));
        }
        foreach (var (day, rows) in perfDays.Where(kv => kv.Key >= DateTime.Today.AddDays(-8)))
            File.WriteAllLines(Path.Combine(dir, $"perf-{day:yyyy-MM-dd}.csv"), [History.PerfHeader, .. rows]);
        File.WriteAllLines(Path.Combine(dir, "sessions.csv"), [History.SessionHeader, .. sessions]);
        File.WriteAllLines(Path.Combine(dir, "daily.csv"), [History.DailyHeader, .. daily]);

        // Events: a little of everything Windows reports, and a driver update.
        var events = new List<(DateTime, string, string)>
        {
            (now.AddDays(-12).AddHours(-3), "update", "Installed: 2026-11 Cumulative Update for Windows 11 Version 25H2 for x64-based Systems"),
            (now.AddDays(-20).AddHours(-5), "setting", "Power plan: Balanced → High performance"),
            (now.AddDays(-9).AddHours(-5), "change", "GPU driver: 591.44 → 592.10"),
            (now.AddDays(-6).AddHours(-2), "shutdown", "Unexpected restart or power loss (Windows wasn't shut down cleanly: a crash, freeze or power cut)"),
            (now.AddDays(-4).AddHours(-6), "hardware", "Corrected hardware error: Component: PCI Express Root Port; Error Source: Advanced Error Reporting (PCI Express)"),
            (now.AddDays(-2).AddHours(-4), "crash", "eldenring.exe crashed in ntdll.dll (code c0000005)"),
            (now.AddDays(-1).AddHours(-1), "driver", "The display driver stopped responding and recovered"),
            (now.AddHours(-3), "security", @"Defender quarantined Trojan:Win32/Suschil!rfn (severe): D:\Downloads\Some Mod 1.3.2.zip"),
            (now.AddHours(-2.6), "security", @"Restored from Defender's quarantine: Trojan:Win32/Suschil!rfn (severe): D:\Downloads\Some Mod 1.3.2.zip"),
            (now.AddHours(-2.6), "security", @"Defender now skips the file D:\Downloads\Some Mod 1.3.2.zip (for now: it was restored or allowed)"),
            (now.AddHours(-5), "device", "Xbox controller connected"),
            (now.AddHours(-4).AddMinutes(-42), "background", "Defender's full scan ran for 41 min, started by hand or by a program"),
            (now.AddHours(-4).AddMinutes(-41), "busy", "Busy without a game for 42 min (CPU 93%, GPU 2%). Busiest: MsMpEng.exe 88%, firefox.exe 2.1%, dwm.exe 0.8%"),
            (now.AddDays(-1).AddHours(-3), "busy", "RESIDENT EVIL 2  BIOHAZARD RE2 stuttered: 6 frames over 50 ms in 20 s. Busy besides the game: " +
                                                    "steamwebhelper.exe 4.2%, Discord.exe 1.1%, dwm.exe 0.9% (all others together 7.5%); the game itself 31%"),
            (now.AddDays(-2).AddHours(-6), "busy", "Busy without a game for 6 min (CPU 24%, GPU 41%). Busiest: steam.exe 18%, steamwebhelper.exe 3.0%. On the GPU: wallpaper64.exe 38%"),
            (now.AddDays(-3).AddHours(-2), "busy", "Memory nearly full for 14 min (up to 93% of 64 GB). Most memory: SkyrimSE.exe 21.4 GB, firefox.exe 9.8 GB, ModOrganizer.exe 3.1 GB"),
            (now.AddDays(-6), "startup", "Programs that start by themselves, listed for the first time: 143 drivers, 74 services, 188 scheduled tasks, 7 Run key entries, 2 logon settings. New ones are noted from now on"),
            (now.AddDays(-1).AddHours(-5), "startup", @"Starts by itself now: the scheduled task \Opera scheduled Autoupdate 1765432100: %USERPROFILE%\AppData\Local\Programs\Opera\opera_autoupdate.exe"),
            (now.AddHours(-7), "startup", @"Starts by itself now: the Run key entry Updater (you): powershell.exe -w hidden -enc SQBFAFgA…"),
        };
        foreach (var g in events.GroupBy(e => e.Item1.ToString("yyyy-MM")))
            File.WriteAllLines(Path.Combine(dir, $"events-{g.Key}.csv"), [History.EventHeader, .. g.OrderBy(e => e.Item1).Select(e => Csv.Line(e.Item1, e.Item2, e.Item3))]);

        // Batteries: the mouse runs down slowly and was charged two days ago; the headset needs charging most days.
        var bat = new List<(DateTime T, string Dev, int P, bool C)>();
        int mouse = 100, headset = 100;
        for (var t = now.AddDays(-12); t < now; t = t.AddMinutes(30))
        {
            bool evening = t.Hour is >= 14 and < 24;
            if (Math.Abs((t - now.AddDays(-2)).TotalHours) < 1.5) { mouse = Math.Min(100, mouse + 20); bat.Add((t, "Mouse", mouse, true)); continue; }
            if (evening && rnd.NextDouble() < 0.35) bat.Add((t, "Mouse", --mouse, false));
            if (evening) { headset -= 3; if (headset < 15) { headset = 100; bat.Add((t, "Headset", 100, true)); } else bat.Add((t, "Headset", headset, false)); }
        }
        bat.Add((now.AddMinutes(-20), "Spare headset battery", 100, false));
        foreach (var g in bat.GroupBy(b => b.T.ToString("yyyy-MM")))
            File.WriteAllLines(Path.Combine(dir, $"batteries-{g.Key}.csv"), [History.BatteryHeader, .. g.Select(b => Csv.Line(b.T, b.Dev, b.P, b.C))]);

        // The real hardware list and disks of this PC (what --hardware shows), plus the devices.
        var hw = HardwareInventory.Collect([]);
        hw["Device: ROG Harpe Ace Aim Lab Edition"] = "ROG Harpe Ace Aim Lab Edition";
        hw["Device: Razer Huntsman Elite"] = "firmware v1.3, Nordic layout";
        hw["Device: Arctis Nova Pro Wireless"] = "base station";
        File.WriteAllText(Path.Combine(dir, "hardware.json"), JsonSerializer.Serialize(hw, new JsonSerializerOptions { WriteIndented = true }));
        var disks = DiskHealth.Read();
        var diskLines = disks.Select(d => Csv.Line(DateTime.Today.ToString("yyyy-MM-dd"), d.Name, d.Model, Math.Round(d.SizeGb), d.FreeGb is double f ? Math.Round(f) : null,
            d.Drives, d.TempC ?? 41, d.WearPct ?? 2, d.SparePct ?? 100, d.MediaErrors ?? 0, d.PowerOnHours ?? 3120, d.UnsafeShutdowns ?? 14));
        File.WriteAllLines(Path.Combine(dir, "disks.csv"), [History.DiskHeader, .. diskLines]);
        return true;
    }

    private sealed class SessionAcc
    {
        private readonly History.Stat _cpu = new(), _gpuT = new(), _fps = new(), _gpu = new(), _core = new();
        public void Add(double cpuT, double gpuT, int fps, int gpu, int core) { _cpu.Add(cpuT); _gpuT.Add(gpuT); _fps.Add(fps); _gpu.Add(gpu); _core.Add(core); }
        public double? Cpu => _cpu.Max is double v ? Math.Round(v) : null;
        public double? GpuT => _gpuT.Max is double v ? Math.Round(v) : null;
        public double? Gpu => _gpu.Avg;
        public double? Core => _core.Max;
        public double? Fps => _fps.Avg;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    /// <summary>
    /// The shutdown path: 40 seconds of a pretend game fed to a history, then the tray's hidden window gets Windows'
    /// WM_QUERYENDSESSION and WM_ENDSESSION. The game session and the rest must be on disk afterwards.
    /// </summary>
    public static int EndSessionTest()
    {
        // A new folder with a random name (fails if it exists): an elevated run must not use one another program put there first.
        string dir = Directory.CreateTempSubdirectory("geartray-endsession-test-").FullName;
        var cfg = new HistorySettings();
        var history = new History(dir, () => cfg, () => [], _ => false);
        using var me = Process.GetCurrentProcess();
        var game = new GameSession("Test game", (uint)me.Id, me.StartTime.ToFileTime());
        var stats = new PcStatsInfo(30, 10, 64, 90, 65, 8, 16, 70, 150, 100, 150) { CpuCoreMax = 60, GpuPowerW = 250 };
        var start = DateTime.Now.AddSeconds(-40);
        for (int i = 0; i < 40; i++) history.OnSample(new PcSample(start.AddSeconds(i), stats, 0.1, 0.01, game));
        Console.WriteLine($"Fed 40 seconds of \"{game.Name}\"; on disk before the shutdown messages: {(Directory.Exists(dir) ? Directory.GetFiles(dir).Length : 0)} file(s)");

        using var window = new UI.DeviceChangeWindow(() => { }, () => { }, _ => { }, () => { },
            final => { if (final) history.SessionEnding(); else history.Flush(); });
        SendMessageW(window.Handle, 0x0011, IntPtr.Zero, IntPtr.Zero);   // WM_QUERYENDSESSION
        Console.WriteLine($"After WM_QUERYENDSESSION: perf rows on disk {PerfRows()}, session rows {Rows("sessions.csv")}");
        SendMessageW(window.Handle, 0x0016, (IntPtr)1, IntPtr.Zero);     // WM_ENDSESSION, ending
        history.OnSample(new PcSample(DateTime.Now, stats, 0, 0, game)); // after the end: must be ignored
        history.Flush();
        int sessions = Rows("sessions.csv");
        var events = Directory.GetFiles(dir, "events-*.csv").SelectMany(File.ReadAllLines).Skip(1).ToList();
        Console.WriteLine($"After WM_ENDSESSION: perf rows {PerfRows()}, session rows {sessions}");
        foreach (var e in events) Console.WriteLine("  event: " + e);
        bool ok = PerfRows() == 40 && sessions == 1 && events.Any(e => e.Contains("Test game ended")) && events.Any(e => e.Contains("Windows is shutting down"));
        Console.WriteLine(ok ? "PASS: everything was saved" : "FAIL");
        try { Directory.Delete(dir, recursive: true); } catch (Exception) { }
        return ok ? 0 : 1;

        int Rows(string file) => File.Exists(Path.Combine(dir, file)) ? File.ReadAllLines(Path.Combine(dir, file)).Length - 1 : 0;
        int PerfRows() => Directory.Exists(dir) ? Directory.GetFiles(dir, "perf-*.csv").Sum(f => File.ReadAllLines(f).Length - 1) : 0;
    }

    /// <summary>
    /// 0.16.0's history fixes: (1) a file held open by another program (as Excel does) loses no rows, they arrive once
    /// it's closed; (2) a run that ends without a normal exit (a crash) keeps its game session and is noted at the
    /// next start; (3) a session the PC slept through counts only the time the game was running.
    /// </summary>
    public static int GapsTest()
    {
        string dir = Directory.CreateTempSubdirectory("geartray-gaps-test-").FullName; // random name, see EndSessionTest
        var cfg = new HistorySettings();
        using var me = Process.GetCurrentProcess();
        var game = new GameSession("Test game", (uint)me.Id, me.StartTime.ToFileTime());
        var stats = new PcStatsInfo(30, 10, 64, 90, 65, 8, 16, 70, 150, 100, 150) { CpuCoreMax = 60, GpuPowerW = 250 };
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }
        int Rows(string file) => File.Exists(Path.Combine(dir, file)) ? File.ReadAllLines(Path.Combine(dir, file)).Length - 1 : 0;
        int PerfRows() => Directory.GetFiles(dir, "perf-*.csv").Sum(f => File.ReadAllLines(f).Length - 1);
        try
        {
            // (1) locked file
            var h1 = new History(dir, () => cfg, () => [], _ => false);
            h1.Start();
            var start = DateTime.Now.AddMinutes(-5);
            for (int i = 0; i < 30; i++) h1.OnSample(new PcSample(start.AddSeconds(i), stats, 0.1, 0.01, game));
            h1.Flush();
            int before = PerfRows();
            string perf = Directory.GetFiles(dir, "perf-*.csv").Single();
            using (new FileStream(perf, FileMode.Open, FileAccess.Read, FileShare.None)) // what Excel does
            {
                for (int i = 30; i < 60; i++) h1.OnSample(new PcSample(start.AddSeconds(i), stats, 0.1, 0.01, game));
                h1.Flush();
            }
            Check(before == 30, $"30 rows written before the file was locked ({before})");
            h1.Flush();
            Check(PerfRows() == 60, $"all 60 rows on disk after the file was closed again ({PerfRows()})");

            // (2) crash in the middle of the session: no Stop/Dispose, a new History starts on the same folder
            Check(File.Exists(Path.Combine(dir, "open.json")), "open.json exists while running");
            var h2 = new History(dir, () => cfg, () => [], _ => false);
            h2.Start();
            h2.Flush();
            var events = Directory.GetFiles(dir, "events-*.csv").SelectMany(File.ReadAllLines).ToList();
            Check(Rows("sessions.csv") == 1, $"the crashed run's game session was kept ({Rows("sessions.csv")} row)");
            Check(events.Any(e => e.Contains("stopped unexpectedly")), "an event says GearTray stopped unexpectedly");
            Check(h2.UnexpectedEndAt is not null, "the new run knows the last one ended unexpectedly");
            h2.Dispose();
            Check(!File.Exists(Path.Combine(dir, "open.json")), "open.json is gone after a normal exit");

            // (3) 10 minutes of play, 8 hours asleep, 10 more minutes
            var h3 = new History(dir, () => cfg, () => [], _ => false);
            h3.Start();
            var t = DateTime.Now.AddHours(-9);
            var game2 = game with { Name = "Sleepy game" };
            for (int i = 0; i < 600; i++) h3.OnSample(new PcSample(t.AddSeconds(i), stats, 0, 0, game2));
            t = t.AddHours(8);
            for (int i = 0; i < 600; i++) h3.OnSample(new PcSample(t.AddSeconds(i), stats, 0, 0, game2));
            h3.Dispose();
            var row = History.ReadSessions(dir).LastOrDefault(r => r.Game == "Sleepy game");
            Check(row is { Minutes: 20 }, $"a session the PC slept through counts 20 minutes, not 8 h 20 min ({row?.Minutes})");

            // (4) a file deleted or emptied while GearTray runs gets its header again: without one no row could be read
            var h4 = new History(dir, () => cfg, () => [], _ => false);
            h4.Start();
            var now = DateTime.Now;
            string today = Path.Combine(dir, $"perf-{now:yyyy-MM-dd}.csv");
            foreach (bool delete in new[] { true, false })
            {
                h4.OnSample(new PcSample(now, stats, 0.1, 0.01, game));
                h4.Flush();
                if (delete) File.Delete(today); else File.WriteAllText(today, "");
                h4.OnSample(new PcSample(now, stats, 0.1, 0.01, game));
                h4.Flush();
                Check(Csv.Rows(today).ToList() is { Count: 1 } one && one[0].Time("time") is not null, $"a file {(delete ? "deleted" : "emptied")} meanwhile starts again with its header");
            }

            // (5) open.json cut short by a power cut still tells that the run ended unexpectedly
            File.WriteAllText(Path.Combine(dir, "open.json"), "");
            var h5 = new History(dir, () => cfg, () => [], _ => false);
            h5.Start();
            Check(h5.UnexpectedEndAt is DateTime at && (DateTime.Now - at).Duration() < TimeSpan.FromMinutes(1), "an empty open.json counts as an unexpected end, at the time it was written");

            // (6) small traffic adds up
            string quiet = Path.Combine(dir, "perf-2026-01-05.csv");
            var minute = new History(dir, () => cfg, () => [], _ => false);
            var day = new DateTime(2026, 1, 5, 10, 0, 0);
            for (int i = 0; i < 180; i++) minute.OnSample(new PcSample(day.AddSeconds(i), stats, 0.04, 0.012, null));
            minute.Flush();
            var slow = Csv.Rows(quiet).First();
            Check(slow.Num("down_mbs") == 0.04 && slow.Num("up_mbs") == 0.012, $"0.04 MB/s isn't rounded away ({slow.Str("down_mbs")}, {slow.Str("up_mbs")})");

            // (7) compressing a file some program keeps open: nothing changes, and later its rows are there once
            cfg.CompressAfterDays = 1; cfg.KeepDetailDays = 0;
            int rows = Csv.Rows(quiet).Count();
            using (new FileStream(quiet, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) // reads along, but doesn't let it be deleted
            {
                h5.Cleanup(cfg);
                h5.Cleanup(cfg);
                Check(File.Exists(quiet) && !File.Exists(quiet + ".gz"), "a file kept open by another program isn't compressed halfway");
            }
            h5.Cleanup(cfg);
            Check(!File.Exists(quiet) && Csv.Rows(quiet + ".gz").Count() == rows, $"once it's closed it is, with every row once ({Csv.Rows(quiet + ".gz").Count()} of {rows})");
            // … and one cut short between the two steps is finished
            File.Move(quiet + ".gz", quiet + ".gz.tmp");
            File.WriteAllText(quiet + ".gone", "x");
            h5.Cleanup(cfg);
            Check(Csv.Rows(quiet + ".gz").Count() == rows && !File.Exists(quiet + ".gone") && !File.Exists(quiet + ".gz.tmp"), "a compression a crash cut short is finished");

            // (8) after "Delete all history" the last 30 days don't come back
            h5.DeleteAll();
            var state = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "state.json")))!;
            Check(new[] { "EventsUntil", "SecurityUntil", "ScansUntil" }.All(k => (DateTime.Now - state[k]!.GetValue<DateTime>()).Duration() < TimeSpan.FromMinutes(1))
                  && Directory.GetFiles(dir).Length == 1, "after deleting everything, Windows' reports are read from now on");
            h5.Dispose();
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (Exception) { } }
        Console.WriteLine(ok ? "PASS: all history gap checks" : "FAIL");
        return ok ? 0 : 1;
    }

    /// <summary>
    /// Offline checks of "what was busy": fake readings (a minute passes every quarter second) while a thread of this
    /// process spins, so this program is the busy one; a fake hitch count and GPU reading. No files are touched.
    /// </summary>
    public static int BusyTest()
    {
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }
        var written = new List<(DateTime Time, string Text)>();
        int hitches = 0;
        var gpu = new List<(string, double)> { ("fake-gpu.exe", 55) };
        var watch = new BusyWatch((t, text) => { lock (written) written.Add((t, text)); }, () => hitches, () => gpu);
        string me = Path.GetFileName(Environment.ProcessPath ?? "GearTray.exe");
        var stop = false;
        var spinner = new Thread(() => { while (!Volatile.Read(ref stop)) { } }) { IsBackground = true };
        spinner.Start();
        PcStatsInfo Stats(int cpu, int gpuLoad) => new(cpu, 8, 32, gpuLoad, 50, 2, 16);

        // The spinning program has to be named, unless three others really were busier meanwhile (Steam unpacking a
        // download, a compiler): measured here beside the watcher, so a busy PC neither fails the check nor empties it.
        TimeSpan Mine() { using var p = System.Diagnostics.Process.GetCurrentProcess(); return p.TotalProcessorTime; }
        (ProcessSnapshot All, TimeSpan Mine) Now() => (ProcessSnapshot.Take(), Mine());
        void Named(string? text, (ProcessSnapshot All, TimeSpan Mine) from, string what)
        {
            long spun = (Mine() - from.Mine).Ticks;
            var used = ProcessSnapshot.Take().Since(from.All).ByName;
            long own = used.GetValueOrDefault(me);
            Check(own >= spun * 0.9 && spun > 0, $"{what}: its CPU time is measured ({own / 1e7:0.0} s; Windows says {spun / 1e7:0.0} s)");
            int busier = used.Count(u => !u.Key.Equals(me, StringComparison.OrdinalIgnoreCase) && u.Value > own * 0.9);
            bool named = text is not null && text.IndexOf("Busiest: ", StringComparison.Ordinal) is int at and >= 0 && text[at..].Contains($"{me} ", StringComparison.OrdinalIgnoreCase);
            Check(named || busier >= 3, $"{what}: named if it is among the three busiest{(named ? "" : $" (not named: {busier} others were as busy or busier)")}");
        }
        var t0 = new DateTime(2026, 12, 13, 18, 39, 0);
        try
        {
            // Desktop: quiet minute, then 3 busy minutes (CPU 50%), then quiet.
            void Minutes(DateTime from, int count, int cpu, int gpuLoad)
            {
                for (int m = 0; m < count; m++)
                {
                    for (int s = 0; s < 60; s++) watch.OnSample(new PcSample(from.AddMinutes(m).AddSeconds(s), Stats(cpu, gpuLoad), null, null, null));
                    Thread.Sleep(250);
                }
            }
            Minutes(t0, 1, 3, 1);
            var spinFrom = Now();
            Minutes(t0.AddMinutes(1), 3, 50, 1);
            Minutes(t0.AddMinutes(4), 2, 3, 1);
            var busy = written.LastOrDefault();
            Console.WriteLine("  " + busy.Text);
            Check(written.Count == 1 && busy.Time == t0.AddMinutes(1), "a 3-minute busy stretch is written once, at its start");
            Check(busy.Text?.StartsWith("Busy without a game for 3 min (CPU 50%") == true, "it says how long and how busy");
            Named(busy.Text, spinFrom, "the spinning program");

            // A single busy minute isn't written.
            written.Clear();
            Minutes(t0.AddMinutes(10), 1, 60, 1);
            Minutes(t0.AddMinutes(11), 2, 3, 1);
            Check(written.Count == 0, "one busy minute alone is not written");

            // A busy GPU: the per-program GPU reading (fake here) is added.
            written.Clear();
            Minutes(t0.AddMinutes(20), 3, 5, 60);
            Thread.Sleep(300); // the GPU reading runs on a pool thread
            Minutes(t0.AddMinutes(23), 2, 3, 1);
            Console.WriteLine("  " + written.LastOrDefault().Text);
            Check(written.Count == 1 && written[0].Text.Contains("On the GPU: fake-gpu.exe 55%"), "a busy GPU names the program using it");

            // Sleep in the middle of a stretch: closed at the gap, not stretched over the night.
            written.Clear();
            Minutes(t0.AddMinutes(30), 3, 50, 1);
            Minutes(t0.AddHours(8), 2, 3, 1);
            Check(written.Count == 1 && written[0].Text.Contains("for 2 min"), $"a stretch cut by sleep ends there ({(written.Count > 0 ? written[0].Text[..40] : "none")})");

            // A game: this process is the game, so the spinning thread counts as the game itself.
            written.Clear();
            var game = new GameSession("Test game", (uint)Environment.ProcessId, 1);
            var g0 = t0.AddHours(10);
            void GameSeconds(DateTime from, int count, int hitchEvery)
            {
                for (int s = 0; s < count; s++)
                {
                    watch.OnSample(new PcSample(from.AddSeconds(s), Stats(30, 95), null, null, game));
                    if (hitchEvery > 0 && s % hitchEvery == hitchEvery - 1) hitches++; // seen at the next reading
                    Thread.Sleep(10);
                }
            }
            GameSeconds(g0, 20, 0);            // smooth
            GameSeconds(g0.AddSeconds(20), 20, 2); // 10 hitches in 20 s
            GameSeconds(g0.AddSeconds(40), 30, 0); // smooth again
            Console.WriteLine("  " + written.LastOrDefault().Text);
            Check(written.Count == 1 && written[0].Text.StartsWith("Test game stuttered: 10 frames over 50 ms in 20 s"), "a stutter burst is one event with its hitch count");
            // The installed GearTray has the same name and may be doing something too: a small share of its own is fine.
            double Share(string before) => System.Text.RegularExpressions.Regex.Match(written.FirstOrDefault().Text ?? "", System.Text.RegularExpressions.Regex.Escape(before) + @" ([\d.]+)%") is { Success: true } m
                ? double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            Check(written.Count == 1 && Share("the game itself") > 3 && Share(me) < Share("the game itself") / 2, $"the game's own share is apart from the others ({Share("the game itself")}%, others of its name {Share(me)}%)");

            // 2 hitches in 10 s isn't stutter.
            written.Clear();
            GameSeconds(g0.AddSeconds(80), 10, 5);
            GameSeconds(g0.AddSeconds(90), 20, 0);
            Check(written.Count == 0, "two hitches in 10 seconds are not written");

            // Finish closes an open stretch (GearTray stopping).
            written.Clear();
            watch.Finish();
            Minutes(t0.AddHours(12), 3, 70, 1);
            watch.Finish();
            Check(written.Count == 1, "stopping writes a stretch that is still open");

            // Memory nearly full: 30 of 32 GB for 3 minutes, with a quiet CPU.
            written.Clear();
            void MemoryMinutes(DateTime from, int count, double usedGb)
            {
                for (int m = 0; m < count; m++)
                {
                    for (int s = 0; s < 60; s++)
                        watch.OnSample(new PcSample(from.AddMinutes(m).AddSeconds(s), new PcStatsInfo(3, usedGb, 32, 1, 50, 2, 16), null, null, null));
                    Thread.Sleep(50);
                }
            }
            var m0 = t0.AddHours(14);
            MemoryMinutes(m0, 1, 8);
            MemoryMinutes(m0.AddMinutes(1), 3, 30);
            MemoryMinutes(m0.AddMinutes(4), 2, 8);
            Console.WriteLine("  " + written.LastOrDefault().Text);
            Check(written.Count == 1 && written[0].Time == m0.AddMinutes(1) && written[0].Text.StartsWith("Memory nearly full for 3 min (up to 94% of 32 GB). Most memory: "),
                "3 minutes of nearly full memory are one event naming the programs");
            written.Clear();
            MemoryMinutes(m0.AddMinutes(10), 1, 30);
            MemoryMinutes(m0.AddMinutes(11), 2, 8);
            Check(written.Count == 0, "one minute of nearly full memory is not written");
        }
        finally { Volatile.Write(ref stop, true); }

        // Notifications from the watcher: heat, a busy GPU and CPU, an upload, full memory.
        var alerts = new List<(string Category, string Title, string Text)>();
        var events = new List<string>();
        var live = new BusyWatch((t, text) => { lock (events) events.Add(text); }, () => 0, () => [("fake-gpu.exe", 70)],
            (c, title, text) => { lock (alerts) alerts.Add((c, title, text)); });
        var spin2 = false;
        var spinner2 = new Thread(() => { while (!Volatile.Read(ref spin2)) { } }) { IsBackground = true };
        spinner2.Start();
        try
        {
            var a0 = new DateTime(2026, 12, 14, 10, 0, 0);
            void Feed(DateTime from, int minutes, int cpu, int gpu, int cpuTemp, int gpuTemp, double usedGb, double? up)
            {
                for (int m = 0; m < minutes; m++)
                {
                    for (int s = 0; s < 60; s++)
                        live.OnSample(new PcSample(from.AddMinutes(m).AddSeconds(s), new PcStatsInfo(cpu, usedGb, 32, gpu, gpuTemp, 2, 16, CpuTemp: cpuTemp), null, up, null));
                    Thread.Sleep(60);
                }
            }
            Feed(a0, 1, 3, 1, 60, 50, 8, 0);
            Feed(a0.AddMinutes(1), 3, 3, 1, 96, 50, 8, 0);   // CPU hot for 3 minutes
            Feed(a0.AddMinutes(4), 1, 3, 1, 70, 50, 8, 0);
            Check(alerts.Count(a => a.Title == "CPU running hot") == 1, $"CPU at 96 °C for 3 minutes: one notification ({alerts.Count})");
            Check(events.Any(e => e == "CPU at 95 °C or more for 3 min (up to 96 °C)"), $"and one event when it cools down ({string.Join(" / ", events)})");
            alerts.Clear(); events.Clear();
            Feed(a0.AddMinutes(10), 11, 5, 60, 60, 70, 8, 0); // GPU busy for 11 minutes
            Feed(a0.AddMinutes(21), 2, 3, 1, 60, 50, 8, 0);
            var gpuAlert = alerts.FirstOrDefault(a => a.Title == "GPU busy without a game");
            Console.WriteLine("  " + gpuAlert.Text);
            Check(alerts.Count(a => a.Title == "GPU busy without a game") == 1 && gpuAlert.Text.Contains("fake-gpu.exe 70%"), "the GPU busy for 10 minutes: one notification naming the program");
            alerts.Clear(); events.Clear();
            var spinFrom = Now();
            Feed(a0.AddMinutes(30), 31, 40, 1, 60, 50, 8, 0); // CPU busy for 31 minutes (this program spinning)
            Feed(a0.AddMinutes(61), 2, 3, 1, 60, 50, 8, 0);
            var cpuAlert = alerts.FirstOrDefault(a => a.Title == "CPU busy without a game");
            Console.WriteLine("  " + cpuAlert.Text);
            Check(alerts.Count(a => a.Title == "CPU busy without a game") == 1, "the CPU busy for 30 minutes: one notification");
            Named(cpuAlert.Text, spinFrom, "the CPU busy for 30 minutes");
            alerts.Clear(); events.Clear();
            Feed(a0.AddMinutes(70), 11, 3, 1, 60, 50, 8, 2.0); // uploading 2 MB/s for 11 minutes
            Feed(a0.AddMinutes(81), 2, 3, 1, 60, 50, 8, 0);
            Console.WriteLine("  " + alerts.FirstOrDefault(a => a.Title == "Uploading without a game").Text);
            Console.WriteLine("  " + events.FirstOrDefault(e => e.StartsWith("Uploading")));
            Check(alerts.Count(a => a.Title == "Uploading without a game") == 1, "uploading for 10 minutes: one notification");
            Check(events.Any(e => e.StartsWith("Uploading without a game for 11 min (1.3 GB sent, up to 2.0 MB/s)")), "and one event with how much was sent");
            alerts.Clear(); events.Clear();
            Feed(a0.AddMinutes(90), 3, 3, 1, 60, 50, 30, 0); // memory nearly full for 3 minutes
            Feed(a0.AddMinutes(93), 2, 3, 1, 60, 50, 8, 0);
            Check(alerts.Count(a => a.Title == "Memory nearly full") == 1, "memory nearly full for 2 minutes: one notification");
            Check(alerts.All(a => a.Category == "busy"), "they are all 'busy' notifications");
        }
        finally { Volatile.Write(ref spin2, true); }
        Check(BusyWatch.Columns("CPU at 95 °C or more for 40 min (up to 96 °C)") == ("CPU hot: 40 min, up to 96 °C", ""), "table cells for heat");
        Check(BusyWatch.Columns("GPU at 85 °C or more for 3 min (up to 87 °C), in Skyrim Special Edition") == ("GPU hot: 3 min, up to 87 °C", "Skyrim Special Edition"), "table cells for heat in a game");
        Check(BusyWatch.Columns("Uploading without a game for 11 min (1.3 GB sent, up to 2.0 MB/s). Busiest on the CPU meanwhile: OneDrive.exe 3%")
              == ("Upload: 11 min, 1.3 GB", "CPU meanwhile: OneDrive.exe 3%"), "table cells for an upload");

        // Which events become notifications.
        Check(History.SecurityTitle(@"Defender quarantined Trojan:Win32/X (severe): C:\x.zip") is null, "a threat Defender dealt with: no notification (Defender shows its own)");
        Check(History.SecurityTitle(@"Defender found Trojan:Win32/X (severe) and couldn't deal with it: C:\x.exe") == "Microsoft Defender found a threat", "a threat it couldn't deal with: notified");
        Check(History.SecurityTitle(@"Defender now skips the program C:\x\miner.exe") == "Something was excluded from Defender's scans", "a new exclusion: notified");
        Check(History.SecurityTitle(@"Defender now skips the file C:\x.zip (for now: it was restored or allowed)") is null, "your own restore: no notification");
        Check(History.SecurityTitle("Defender's real-time protection was turned off") == "Defender's protection was turned off", "protection off: notified");
        Check(History.ProblemTitle("crash", "game.exe crashed in x.dll") == "A game crashed" && History.ProblemTitle("update", "Installed: x") is null, "crashes notify, updates don't");
        Check(History.ProblemTitle("crash", "Blue screen: x") == "Windows stopped with a blue screen" && History.ProblemTitle("crash", "GearTray.exe crashed in x.dll") == "GearTray stopped unexpectedly",
            "a blue screen and GearTray's own crash aren't called a game's");
        Check(!StartupPrograms.IsNotable(new("scheduled task", @"\Microsoft\Windows\UpdateOrchestrator\Schedule Work", @"%systemroot%\system32\usoclient.exe")), "a Windows task: no notification");
        Check(!StartupPrograms.IsNotable(new("service", "BITS", @"%SystemRoot%\System32\svchost.exe hosting %SystemRoot%\System32\qmgr.dll")), "a Windows service: no notification");
        Check(StartupPrograms.IsNotable(new("service", "Evil", @"%SystemRoot%\System32\svchost.exe hosting C:\ProgramData\evil.dll")), "a shared service host running a DLL from elsewhere: notified");
        Check(StartupPrograms.IsNotable(new("Run key entry", "Updater (you)", @"powershell.exe -w hidden -enc AAA")), "powershell starting by itself: notified");
        Check(StartupPrograms.IsNotable(new("Run key entry", "Discord (you)", @"%USERPROFILE%\AppData\Local\Discord\Update.exe")), "a program from your folder: notified");
        Check(StartupPrograms.IsNotable(new("driver", "vgk", @"\SystemRoot\System32\drivers\vgk.sys")), "a new kernel driver (anti-cheat, say): notified");
        Check(!StartupPrograms.IsNotable(new("driver", "usbxhci2", @"\SystemRoot\System32\DriverStore\FileRepository\x.inf_amd64_0123456789abcdef\x.sys")),
            "a device's driver from the driver store: no notification");

        // Disks: nearly full, worn out, failing; each warned about once for as long as it lasts.
        DiskInfo Disk(double free, double size, int? wear = 3, int? spare = 100, int critical = 0) => new("Disk 0", "Some SSD", size, free, "C:", 40, wear, spare, 0, 1000, 5)
            { Volumes = [new("C:", free, size)], SpareLimitPct = 10, Critical = critical };
        string[] Keys(DiskInfo d, params string[] known) => [.. DiskHealth.Warnings([d], known).Select(w => w.Title)];
        Check(Keys(Disk(1382, 1862)).Length == 0 && Keys(Disk(60, 1862)).Length == 0 && Keys(Disk(40, 250)).Length == 0, "room enough, or more than 10% free: no disk warning");
        Check(Keys(Disk(40, 1862)) is ["C: is nearly full"] && Keys(Disk(20, 250)) is ["C: is nearly full"] && Keys(Disk(0.2, 0.5)).Length == 0, "less than 50 GB and 10% free: warned, but not a tiny partition");
        Check(Keys(Disk(55, 1862), "space C:").Length == 1 && Keys(Disk(55, 1862)).Length == 0 && Keys(Disk(61, 1862), "space C:").Length == 0, "warned before: it's over at 60 GB, not back and forth at 50");
        Check(Keys(Disk(1000, 1862, wear: 90)) is ["A disk is nearly worn out"] && Keys(Disk(1000, 1862, wear: 89)).Length == 0 && Keys(Disk(1000, 1862, wear: null, spare: null)).Length == 0, "90% of its rated writing used: warned");
        Check(Keys(Disk(1000, 1862, spare: 9)) is ["A disk is failing"] && Keys(Disk(1000, 1862, critical: 8)) is ["A disk is failing"] && Keys(Disk(1000, 1862, critical: 2)).Length == 0,
            "short of spare or a warning from the disk itself: warned; its heat bit alone isn't");
        string[] marks = ["space C:", "space E:", "wear Some SSD C:", "failing USB disk E:"];
        Check(DiskHealth.Lasting(DiskHealth.Warnings([Disk(40, 1862)], []), [Disk(40, 1862)], marks).SequenceEqual(["space C:", "space E:", "failing USB disk E:"]),
            "what lasts and what isn't connected now stays noted, what is over doesn't");

        // Paths that only look like Windows' own, and folders in Windows that any program can write to.
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (string p in new[] { win + @"Update\x.exe", @"%windir%\..\x.exe", win + @"\Temp\x.exe", win + @"\System32\Tasks\x.exe", win + @"\System32\..\..\x.exe" })
            Check(StartupPrograms.IsNotable(new("Run key entry", "x (you)", p)), $"{p}: notified");
        string current = Environment.CurrentDirectory;
        Environment.CurrentDirectory = Environment.SystemDirectory; // as a GearTray started by "Run as administrator" may have it
        foreach (string p in new[] { @"%USERPROFILE%\AppData\Roaming\x.exe", "x.exe", @"%ProgramData%\x.exe" })
            Check(StartupPrograms.IsNotable(new("Run key entry", "x (you)", p)), $"{p}: notified, whatever the current folder is");
        Environment.CurrentDirectory = current;
        foreach (string p in new[] { win + @"\System32\x.exe", @"System32\x.exe", @"\SystemRoot\x.exe", @"\??\" + win + @"\x.exe" })
            Check(!StartupPrograms.IsNotable(new("service", "x", p)), $"{p}: Windows' own");

        // Task files: a hidden one is seen too, and a link leading back up isn't followed.
        string tasks = Directory.CreateTempSubdirectory("geartray-tasks-test-").FullName;
        try
        {
            string Task(string exe) => $"<Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Actions><Exec><Command>{exe}</Command></Exec></Actions></Task>";
            File.WriteAllText(Path.Combine(tasks, "Plain"), Task(@"C:\a\plain.exe"));
            string hidden = Path.Combine(Directory.CreateDirectory(Path.Combine(tasks, "Sub")).FullName, "Hidden");
            File.WriteAllText(hidden, Task(@"C:\a\hidden.exe"));
            File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
            using (var link = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /c mklink /J \"{Path.Combine(tasks, "Sub", "Loop")}\" \"{tasks}\"") { CreateNoWindow = true, UseShellExecute = false })!) link.WaitForExit();
            bool linked = Directory.Exists(Path.Combine(tasks, "Sub", "Loop"));
            var found = StartupPrograms.Tasks(tasks);
            Check(linked && found.Count == 2 && found.Any(e => e.Program.EndsWith("hidden.exe")), $"a hidden task is listed, a link in circles isn't followed ({found.Count} tasks)");
            if (linked) Directory.Delete(Path.Combine(tasks, "Sub", "Loop")); // the link itself, before the rest goes
        }
        finally { try { Directory.Delete(tasks, recursive: true); } catch (Exception) { } }

        // Windows' reports: your folder's name stays out, one power cut is one problem, a clock that was ahead hides nothing.
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Check(WindowsProblems.HideProfile(home + @"\x.exe") == @"%USERPROFILE%\x.exe" && WindowsProblems.HideProfile($@"\Device\HarddiskVolume3{home[2..]}\x.exe") == @"%USERPROFILE%\x.exe"
              && WindowsProblems.HideProfile($"a \"{home}\" b") == "a \"%USERPROFILE%\" b", "your folder is written as %USERPROFILE%, however Windows names the disk");
        Check(WindowsProblems.HideProfile(home + @"2\x.exe") == home + @"2\x.exe", "another folder that only starts the same isn't");
        var boot = new DateTime(2026, 12, 21, 19, 2, 0);
        const string loss = "Unexpected restart or power loss (Windows wasn't shut down cleanly: a crash, freeze or power cut)", was = "The previous shutdown was unexpected";
        Check(WindowsProblems.WithoutRepeats([(boot.AddSeconds(8), "shutdown", was), (boot, "shutdown", loss)]).Select(f => f.Text).SequenceEqual([loss]), "one power cut, reported twice by Windows, is one problem");
        Check(WindowsProblems.WithoutRepeats([(boot, "shutdown", loss), (boot.AddDays(1), "shutdown", was)]).Count == 2, "two on different days are two");
        var said = new List<string>();
        var mark = WindowsProblems.Report([(boot, "shutdown", loss), (boot.AddSeconds(5), "shutdown", was)], boot.AddHours(-1), (_, _, text) => said.Add(text));
        Check(said.Count == 1 && mark == boot.AddSeconds(5), "and the next hourly reading starts after both, so the second doesn't come back alone");
        Check(WindowsProblems.Mark(DateTime.Now.AddHours(9)) <= DateTime.Now && WindowsProblems.Mark(boot) == boot, "a mark from a clock that was ahead counts as now");

        // The Insights table's two cells, from each kind of text.
        var c1 = BusyWatch.Columns("Busy without a game for 42 min (CPU 93%, GPU 2%). Busiest: MsMpEng.exe 88%, firefox.exe 2.1%, dwm.exe 0.8%");
        Check(c1 == ("No game: 42 min, CPU 93%", "MsMpEng.exe 88%, firefox.exe 2.1%, dwm.exe 0.8%"), $"table cells for a busy desktop: {c1}");
        var c2 = BusyWatch.Columns("Busy without a game for 6 min (CPU 24%, GPU 41%). Busiest: steam.exe 18%. On the GPU: wallpaper64.exe 38%");
        Check(c2 == ("No game: 6 min, CPU 24%, GPU 41%", "steam.exe 18%; GPU: wallpaper64.exe 38%"), $"table cells for a busy GPU: {c2}");
        var c3 = BusyWatch.Columns("RE2 stuttered: 6 frames over 50 ms in 20 s. Busy besides the game: Discord.exe 1.1%, dwm.exe 0.9% (all others together 7.5%); the game itself 31%");
        Check(c3 == ("6 hitches in 20 s: RE2", "game 31%; Discord.exe 1.1%, dwm.exe 0.9%"), $"table cells for a stutter: {c3}");
        var c4 = BusyWatch.Columns("RE2 stuttered: 4 frames over 50 ms in 10 s. Nothing else was busy (all others together 0.4%); the game itself 12%");
        Check(c4 == ("4 hitches in 10 s: RE2", "game 12%; nothing else (0.4%)"), $"table cells for a stutter with nothing else busy: {c4}");
        var c5 = BusyWatch.Columns("Defender's full scan ran for 41 min, started by hand or by a program");
        Check(c5 == ("Defender's full scan: 41 min", "started by hand or by a program"), $"table cells for a scan: {c5}");
        var c6 = BusyWatch.Columns("Busy without a game for 1 h 5 min (CPU 30%, GPU 1%). No single program stood out");
        Check(c6 == ("No game: 1 h 5 min, CPU 30%", "no single program"), $"table cells when no program stood out: {c6}");
        var c7 = BusyWatch.Columns("Memory nearly full for 14 min (up to 93% of 64 GB). Most memory: SkyrimSE.exe 21.4 GB, firefox.exe 9.8 GB");
        Check(c7 == ("Memory full: 14 min, up to 93%", "SkyrimSE.exe 21.4 GB, firefox.exe 9.8 GB"), $"table cells for full memory: {c7}");

        // Programs that start by themselves: what's kept of a command, and what counts as new.
        Check(StartupPrograms.Program("\"C:\\Program Files\\Steam\\steam.exe\" -silent") == @"C:\Program Files\Steam\steam.exe", "a quoted program loses its arguments");
        Check(StartupPrograms.Program(@"C:\Windows\system32\svchost.exe -k netsvcs -p") == @"C:\Windows\system32\svchost.exe", "an unquoted program loses its arguments");
        Check(StartupPrograms.Program(@"\SystemRoot\System32\drivers\PawnIO.sys") == @"\SystemRoot\System32\drivers\PawnIO.sys", "a driver's path is kept");
        Check(StartupPrograms.Program(@"rundll32.exe C:\x\evil.dll,Start") == @"rundll32.exe C:\x\evil.dll,Start", "a script host keeps what it runs");
        Check(StartupPrograms.Program(@"""C:\WINDOWS\System32\WindowsPowerShell\v1.0\powershell.exe"" -w hidden -enc AAA") == @"""C:\WINDOWS\System32\WindowsPowerShell\v1.0\powershell.exe"" -w hidden -enc AAA",
            "powershell keeps its arguments");
        var before = new List<StartupPrograms.Entry>
        {
            new("driver", "nvlddmkm", @"\SystemRoot\System32\DriverStore\FileRepository\nv_dispi.inf_amd64_0a1b2c3d4e5f6a7b\nvlddmkm.sys"),
            new("service", "WinDefend", @"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18.25100.9-0\MsMpEng.exe"),
            new("scheduled task", @"\Updater1", @"C:\u\up.exe"),
        };
        var after = new List<StartupPrograms.Entry>
        {
            new("driver", "nvlddmkm", @"\SystemRoot\System32\DriverStore\FileRepository\nv_dispi.inf_amd64_9f8e7d6c5b4a3f2e\nvlddmkm.sys"),
            new("service", "WinDefend", @"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18.26100.4-0\MsMpEng.exe"),
            new("scheduled task", @"\Updater1", @"C:\u\up.exe"),
            new("scheduled task", @"\Updater2", @"C:\u\up.exe"),
            new("Run key entry", "Helper (you)", @"%USERPROFILE%\AppData\Roaming\helper.exe"),
        };
        var newOnes = StartupPrograms.Extra(after, before);
        Check(newOnes.Select(e => e.Name).SequenceEqual(["\\Updater2", "Helper (you)"]), $"a driver or Defender update isn't new; a second updater and a Run entry are ({string.Join(", ", newOnes.Select(e => e.Name))})");
        Check(StartupPrograms.Extra(before, after).Count == 0, "nothing is gone");

        // Defender's scans from this PC's own log (read only).
        var scans = new List<string>();
        WindowsProblems.ReadDefenderScans(DateTime.Now.AddDays(-30), (t, k, text) => scans.Add($"{t:yyyy-MM-dd HH:mm} [{k}] {text}"));
        foreach (var s in scans) Console.WriteLine("  " + s);
        Console.WriteLine(ok ? "PASS: all busy checks" : "FAIL");
        return ok ? 0 : 1;
    }

    /// <summary>
    /// The startup check on this PC (run it elevated, as GearTray runs): how long reading the list takes, the counts,
    /// a few entries of each part, then Check against a scratch file three times: the first lists counts, the second
    /// finds nothing new, the third finds an entry taken out of the file as new and a made-up one as gone.
    /// </summary>
    public static int StartupCheck()
    {
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }
        StartupPrograms.Read(); // warm-up
        var sw = Stopwatch.StartNew();
        using var me = Process.GetCurrentProcess();
        var cpu0 = me.TotalProcessorTime;
        const int n = 5;
        Dictionary<string, List<StartupPrograms.Entry>?> parts = [];
        for (int i = 0; i < n; i++) parts = StartupPrograms.Read();
        me.Refresh();
        Console.WriteLine(FormattableString.Invariant($"Reading the list: {sw.Elapsed.TotalMilliseconds / n:0} ms, {(me.TotalProcessorTime - cpu0).TotalMilliseconds / n:0} ms CPU (hourly, lowest priority)"));
        foreach (var (part, entries) in parts)
        {
            Console.WriteLine($"{part}: {(entries is null ? "can't be read (not elevated?)" : $"{entries.Count} entries")}");
            foreach (var e in entries?.Take(4) ?? []) Console.WriteLine($"    {e.Kind} | {e.Name} | {e.Program}");
        }
        // The services part is what the check below changes; without admin rights it can't be read.
        if (parts.GetValueOrDefault("services2") is null)
        {
            Console.WriteLine("The services can't be read: this check needs admin rights (run it elevated). Nothing checked.");
            return 1;
        }
        // The scratch file in a new folder with a random name: an elevated run must not use a file another program put there first.
        string scratch = Directory.CreateTempSubdirectory("geartray-startup-").FullName;
        string file = Path.Combine(scratch, "startup.json");
        try
        {
            var lines = new List<string>();
            StartupPrograms.Check(file, (t, k, text) => lines.Add(text));
            Console.WriteLine("  " + string.Join(" / ", lines));
            Check(lines.Count == 1 && lines[0].StartsWith("Programs that start by themselves, listed for the first time"), "the first check only lists counts");
            lines.Clear();
            StartupPrograms.Check(file, (t, k, text) => lines.Add(text));
            Check(lines.Count == 0, $"a second check right after finds nothing new ({string.Join(" / ", lines)})");
            // Take one real entry out of the saved list and put a made-up one in.
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
            var services = json["Parts"]!["services2"]!.AsArray();
            string takenOut = services[0]!["Name"]!.GetValue<string>();
            services.RemoveAt(0);
            services.Add(new System.Text.Json.Nodes.JsonObject { ["Kind"] = "service", ["Name"] = "MadeUpService", ["Program"] = @"C:\made\up.exe" });
            File.WriteAllText(file, json.ToJsonString());
            lines.Clear();
            StartupPrograms.Check(file, (t, k, text) => lines.Add(text));
            foreach (var l in lines) Console.WriteLine("  " + l);
            Check(lines.Count == 2 && lines[0].StartsWith($"Starts by itself now: the ") && lines[0].Contains($" {takenOut}: ")
                  && lines[1] == "No longer starts by itself: the service MadeUpService", "a new entry and a gone one are noted");
        }
        finally { try { Directory.Delete(scratch, recursive: true); } catch (Exception) { } }
        Console.WriteLine(ok ? "PASS: all startup checks" : "FAIL");
        return ok ? 0 : 1;
    }

    /// <summary>What "what was busy" costs: a process snapshot, comparing two, and a per-program GPU reading.</summary>
    public static int BusyBench()
    {
        using var me = Process.GetCurrentProcess();
        double CpuMs() { me.Refresh(); return me.TotalProcessorTime.TotalMilliseconds; }
        var first = ProcessSnapshot.Take();
        for (int i = 0; i < 20; i++) first = ProcessSnapshot.Take(first); // warm-up
        long alloc0 = GC.GetAllocatedBytesForCurrentThread();
        double c0 = CpuMs();
        var sw = Stopwatch.StartNew();
        const int n = 500;
        var snap = first;
        for (int i = 0; i < n; i++) snap = ProcessSnapshot.Take(snap);
        double wallMs = sw.Elapsed.TotalMilliseconds / n, cpuMs = (CpuMs() - c0) / n;
        long alloc = (GC.GetAllocatedBytesForCurrentThread() - alloc0) / n;
        Console.WriteLine(FormattableString.Invariant($"Process snapshot: {snap.Processes.Count} processes, {wallMs:0.000} ms wall, {cpuMs:0.000} ms CPU, {alloc / 1024.0:0} KB allocated each"));
        sw.Restart();
        for (int i = 0; i < n; i++) _ = snap.Since(first);
        Console.WriteLine(FormattableString.Invariant($"Comparing two snapshots: {sw.Elapsed.TotalMilliseconds / n:0.000} ms"));
        double desktop = (wallMs + sw.Elapsed.TotalMilliseconds / n) / 60_000 * 100, game = (wallMs + sw.Elapsed.TotalMilliseconds / n) / 10_000 * 100;
        Console.WriteLine(FormattableString.Invariant($"=> desktop (one a minute): {desktop:0.0000}% of one CPU thread; in a game (one every 10 s): {game:0.0000}%"));

        for (int i = 0; i < 3; i++)
        {
            double g0 = CpuMs();
            sw.Restart();
            var list = GpuPrograms.Sample();
            double gCpu = CpuMs() - g0;
            Console.WriteLine(FormattableString.Invariant($"GPU per program #{i + 1}: {sw.ElapsedMilliseconds} ms wall (1000 of it waiting), {gCpu:0} ms CPU; busiest: {string.Join(", ", list.Take(3).Select(x => $"{x.Name} {x.Percent:0.#}%"))}"));
        }
        GC.Collect();
        Console.WriteLine(FormattableString.Invariant($"Process memory now: {me.PrivateMemorySize64 / 1e6:0.0} MB private"));
        return 0;
    }

    /// <summary>Runs the sampler and recorder as the tray would (desktop, then a pretend game) and reports the cost.</summary>
    public static int Bench(int seconds, bool busy = true)
    {
        string dir = Directory.CreateTempSubdirectory("geartray-history-bench-").FullName; // random name, see EndSessionTest
        var cfg = new HistorySettings { BusyPrograms = busy };
        Console.WriteLine($"What was busy: {(busy ? "on" : "off")}");
        var history = new History(dir, () => cfg, () => [], _ => false);
        GameSession? game = null;
        var sampler = new PcSampler(() => game, playing => new SamplerNeeds(Stats: true, Fps: false));
        sampler.Sampled += history.OnSample;
        using var me = Process.GetCurrentProcess();

        (double Ms, double Percent, double TickMs) Phase(string name, int secs)
        {
            sampler.Use("bench", true);
            Thread.Sleep(3000); // warm-up: the first readings start the counters and compile the code
            me.Refresh();
            var cpu0 = me.TotalProcessorTime;
            long t0 = Stopwatch.GetTimestamp();
            Thread.Sleep(secs * 1000);
            me.Refresh();
            double cpu = (me.TotalProcessorTime - cpu0).TotalMilliseconds, wall = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            double tick = sampler.AverageTickMs;
            sampler.Use("bench", false);
            Console.WriteLine(FormattableString.Invariant($"{name}: one reading takes {tick:0.000} ms on average; the whole process used {cpu:0} ms of CPU in {wall / 1000:0} s = {100 * cpu / wall:0.000}% of one CPU thread"));
            return (cpu, 100 * cpu / wall, tick);
        }

        foreach (var (name, ms) in PcStats.Profile(20)) Console.WriteLine(FormattableString.Invariant($"  {name,-20} {ms:0.000} ms"));
        Phase("Desktop (a row a minute)", seconds);
        game = new GameSession("Bench game", (uint)Environment.ProcessId, Process.GetCurrentProcess().StartTime.ToFileTime());
        Phase("In a game (a row every second)", seconds);
        game = null;
        history.Flush();
        var files = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
        long gameBytes = files.Where(f => f.Name.StartsWith("perf-")).Sum(f => f.Length);
        Console.WriteLine(FormattableString.Invariant($"Written: {files.Sum(f => f.Length) / 1024.0:0.0} KB in {files.Count} files (a game hour ≈ {gameBytes / (double)seconds * 3600 / 1e6:0.0} MB before compression)"));

        var sw = Stopwatch.StartNew();
        string perf = files.First(f => f.Name.StartsWith("perf-")).FullName;
        var big = Enumerable.Repeat(File.ReadAllLines(perf).Skip(1), 3600 / Math.Max(1, seconds)).SelectMany(x => x).ToList();
        string hour = Path.Combine(dir, "hour.csv");
        File.WriteAllLines(hour, [History.PerfHeader, .. big]);
        long raw = new FileInfo(hour).Length;
        sw.Restart();
        cfg.CompressAfterDays = 1;
        File.SetLastWriteTime(hour, DateTime.Now.AddDays(-2));
        history.Cleanup(cfg);
        long gz = new FileInfo(hour + ".gz").Length;
        Console.WriteLine(FormattableString.Invariant($"Compressing an hour of game rows: {raw / 1e6:0.00} MB → {gz / 1e6:0.00} MB ({100.0 * gz / raw:0}%), {sw.ElapsedMilliseconds} ms"));

        sampler.Dispose();
        try { Directory.Delete(dir, recursive: true); } catch (Exception) { }
        return 0;
    }
}
