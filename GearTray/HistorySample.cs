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

    public static void Write(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.Delete(f);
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
            (now.AddDays(-9).AddHours(-5), "change", "GPU driver: 591.44 → 592.10"),
            (now.AddDays(-6).AddHours(-2), "shutdown", "Unexpected restart or power loss (Windows wasn't shut down cleanly: a crash, freeze or power cut)"),
            (now.AddDays(-4).AddHours(-6), "hardware", "Corrected hardware error: Component: PCI Express Root Port; Error Source: Advanced Error Reporting (PCI Express)"),
            (now.AddDays(-2).AddHours(-4), "crash", "eldenring.exe crashed in ntdll.dll (code c0000005)"),
            (now.AddDays(-1).AddHours(-1), "driver", "The display driver stopped responding and recovered"),
            (now.AddHours(-3), "security", @"Defender quarantined Trojan:Win32/Suschil!rfn (severe): D:\Downloads\Some Mod 1.3.2.zip"),
            (now.AddHours(-2.6), "security", @"Restored from Defender's quarantine: Trojan:Win32/Suschil!rfn (severe): D:\Downloads\Some Mod 1.3.2.zip"),
            (now.AddHours(-2.6), "security", @"Defender now skips the file D:\Downloads\Some Mod 1.3.2.zip (for now: it was restored or allowed)"),
            (now.AddHours(-5), "device", "Xbox controller connected"),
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
        string dir = Path.Combine(Path.GetTempPath(), $"geartray-endsession-test-{Environment.ProcessId}");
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
        string dir = Path.Combine(Path.GetTempPath(), $"geartray-gaps-test-{Environment.ProcessId}");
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
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (Exception) { } }
        Console.WriteLine(ok ? "PASS: all history gap checks" : "FAIL");
        return ok ? 0 : 1;
    }

    /// <summary>Runs the sampler and recorder as the tray would (desktop, then a pretend game) and reports the cost.</summary>
    public static int Bench(int seconds)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"geartray-history-bench-{Environment.ProcessId}");
        var cfg = new HistorySettings();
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
