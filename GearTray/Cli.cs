using System.Globalization;
using GearTray.Devices;
using GearTray.Hid;
using GearTray.Util;

namespace GearTray;

/// <summary>
/// Command-line mode, used for testing and scripting. Output goes to stdout (or --out FILE).
///   --probe                                   read-only report of every device
///   --mouse key=value ...                     dpi1..dpi4, polling, debounce, angle=on|off, lod=low|high, sleep=MIN, lowbatt=PCT
///   --mouse-light MODE [RRGGBB] [BRIGHTNESS] [--save]
///                                             MODE = off|static|breathing|colorcycle|rainbow|reactive|battery
///   --kb-light EFFECT [RRGGBB] [BRIGHTNESS] [--save]
///                                             EFFECT = off|static|breathing|breathingrandom|spectrum|wave|wave-reverse|
///                                                      reactive|starlight|starlightrandom
///   --kb-gamemode on|off
///   --headset key=value ...                   noise=off|transparency|anc, transparency=1-10, sidetone=0-3, mic=1-10,
///                                             micled=1-10, autooff=MIN, oled=1-10, eq=0-4, eqbands=dB,dB,…(10)
///   --xbox                                    Xbox controllers: XInput state, ids, battery, GIP devices and firmware
///   --xbox-light MODE [0-47]                  MODE = off|on|blinkfast|blinkslow|fadeslow|fadefast
///   --xbox-light-test                         brightest, very dim, slow fade, then Windows' level again
///   --tablet [SECONDS]                        Wacom tablet: details, then the pen, ExpressKeys and battery as reported (the
///                                             cursor doesn't move)
///   --tablet-test                             offline checks of the pen report and the tablet-to-screen mapping
///   --tablet-drive [SECONDS]                  the pen moves the cursor for a while, as the tray has it (saved settings)
///   --install-startup / --uninstall-startup   (must run elevated)
///   --self-test                               every offline check in turn (no device, no admin rights, nothing typed or
///                                             shown, only temp folders written), then a summary; exit code 0 = all passed
///   --setting [NAME [VALUE]]                  the settings, one setting, or a change to one (the running GearTray restarts
///                                             with it; with an elevated GearTray, only from an elevated command line)
///   --status [json]                           what the running GearTray knows now: devices, batteries, CPU temperature, game
///                                             mode (json: status.json as it is); needs no admin rights
///   --export-settings FILE                    the running GearTray writes its settings to FILE (Export settings); without
///                                             one running, the installed GearTray's saved settings are copied
///   --import-settings FILE                    the running GearTray takes FILE's settings and restarts (Import settings);
///                                             with an elevated GearTray, only from an elevated command line
///   --open-test PATH                         open PATH through the desktop's Explorer, as the Open buttons do with admin rights
///   --write-icon FILE.ico [PREVIEW.png]       write GearTray.ico (and a preview sheet) from the logo drawing
///   --theme-preview FILE.png                  sample window in the light and the dark look, captured from the screen
///   --weather PLACE                           look a place up and print its weather now (Open-Meteo)
///   --screens                                 connected monitors and whether each is on
///   --switch-screen                           show only the next monitor (what a "switch screen" macro does)
///   --show-screens N [N…]                     show exactly these screens, numbered left to right (what screen keys held together do)
///   --screen-keys                             set Print Screen / Scroll Lock / Pause up as screen keys 1 / 2 / 3 (while GearTray is stopped)
///   --screen-keys-test                        offline checks of the screen keys: held keys, numbering, closing gaps
/// Global: --trace (log every HID report), --out FILE. Several commands can be chained with ";;".
/// </summary>
internal static partial class Cli
{
    public static readonly string[] Commands =
        ["--probe", "--list-hid", "--mouse", "--mouse-light", "--kb-light", "--kb-gamemode", "--headset", "--install-startup", "--uninstall-startup",
         "--sample-test", "--audio-test", "--kb-frame-test", "--kb-effect-test", "--kb-polling", "--screen-preview", "--screen-test",
         "--mouse-button-test", "--kb-keys-test", "--kb-exit-test", "--screen-data", "--screen-speed", "--fps-test", "--fps-watch", "--cpu-temp", "--xbox", "--xbox-light", "--xbox-light-test",
         "--open-test", "--write-icon", "--theme-preview", "--weather", "--screens", "--switch-screen", "--history-sample", "--history-bench",
         "--hardware", "--endsession-test", "--history-gaps-test", "--games", "--is-game", "--kb-hook-test", "--recovery-test", "--switch-notice-preview", "--settings-test", "--display-requests", "--shortcut-test", "--shortcut-hook-test", "--shortcut-live-test", "--shortcuts-preview", "--add-screen-macro", "--history-repair", "--history-repair-test",
         "--show-screens", "--screen-keys", "--screen-keys-test", "--busy-test", "--busy-bench", "--startup-check", "--tablet", "--tablet-test", "--tablet-drive",
         "--export-settings", "--import-settings", "--status", "--self-test", "--setting", "--clean-start-test", "--ambient-test", "--help", "--start-installed", "--sound-test", "--backup-test", "--update-test", "--pc", "--pc-test", "--hdr", "--hdr-watch", "--hdr-switch-test", "--hdr-test"];

    /// <summary>Runs one command, or several separated by ";;" (one elevation prompt for a whole test sequence).</summary>
    public static int Run(string[] args)
    {
        Log.Echo = true;
        Log.Tag = "cli"; // elevated runs share log.txt with the installed GearTray: mark these lines as the command line's
        HidConnection.Trace = args.Contains("--trace");
        var all = args.Where(a => a != "--trace").ToList();
        int result = 0;
        while (all.Count > 0)
        {
            int sep = all.IndexOf(";;");
            var one = sep < 0 ? all : all.Take(sep).ToList();
            all = sep < 0 ? [] : all.Skip(sep + 1).ToList();
            if (one.Count == 0) continue;
            Console.WriteLine($">>> {string.Join(' ', one)}");
            Log.NoFile = SelfTests.Any(t => t.Command.Equals(one[0], StringComparison.OrdinalIgnoreCase));
            result = Math.Max(result, RunOne(one));
        }
        return result;
    }

    private static int RunOne(List<string> rest)
    {
        string cmd = rest[0].ToLowerInvariant();
        try
        {
            switch (cmd)
            {
                case "--list-hid":
                    foreach (var i in HidEnumerator.Enumerate()) Console.WriteLine(i);
                    return 0;
                case "--install-startup":
                    // update: from build.bat -Update, which wants the GearTray from before back if this one doesn't come up.
                    if (rest.Count > 1 && rest[1] == "update")
                    {
                        string? wrong = Elevation.InstallUpdate();
                        Console.WriteLine(wrong ?? $"GearTray {Application.ProductVersion.Split('+')[0]} with .NET {Environment.Version} is installed and running.");
                        return wrong is null ? 0 : 1;
                    }
                    // later: build.bat starts it itself, without admin rights, as a click on the Start menu does.
                    bool copied = Elevation.InstallStartupTask();
                    Console.WriteLine($"GearTray {Application.ProductVersion.Split('+')[0]} is installed: it starts with admin rights when you sign in.");
                    return !copied || (rest.Count > 1 && rest[1] == "later") || StartInstalled() ? 0 : 1;
                case "--start-installed":
                    return StartInstalled() ? 0 : 1;
                case "--uninstall-startup":
                    Elevation.UninstallStartupTask();
                    Console.WriteLine("Startup task removed.");
                    return 0;
                case "--help":
                    Console.WriteLine($"GearTray {Application.ProductVersion.Split('+')[0]}. Without a command it starts GearTray, or opens its window.");
                    Console.WriteLine("Commands (what each does and takes is under \"Command line\" in README.md):");
                    foreach (var line in Commands.Append("--screenshot").Append("--uninstall").Order(StringComparer.Ordinal).Chunk(4)) Console.WriteLine("  " + string.Concat(line.Select(c => c.PadRight(26))).TrimEnd());
                    Console.WriteLine("--out FILE sends the output to a file; \";;\" between commands runs several.");
                    return 0;
                case "--clean-start-test":
                    return CleanStartTest(child: rest.Count > 1 && rest[1] == "child");
                case "--sound-test":
                    return SoundTest(live: rest.Count > 1 && rest[1] == "live");
                case "--pc":
                    return PcList();
                case "--pc-test":
                    return PcTest();
                case "--hdr":
                    return HdrList(ask: rest.Count > 1 && rest[1] == "ask");
                case "--hdr-watch":
                    return HdrWatch(rest.Count > 1 ? int.Parse(rest[1]) : 60);
                case "--hdr-switch-test":
                    return HdrSwitchTest();
                case "--hdr-test":
                    return HdrTest();
                case "--backup-test":
                    return BackupTest();
                case "--update-test":
                    return UpdateTest(ask: rest.Count > 1 && rest[1] == "ask");
                case "--ambient-test":
                    return AmbientTest(screens: rest.Count > 1 && rest[1] == "screens");
                case "--open-test":
                    ShellOpen.ThroughExplorer(rest[1]);
                    Console.WriteLine($"Explorer was asked to open {rest[1]}");
                    return 0;
                case "--weather":
                {
                    string name = string.Join(' ', rest.Skip(1));
                    var place = Weather.FindPlace(name).GetAwaiter().GetResult();
                    if (place is null) { Console.WriteLine($"No place found for \"{name}\""); return 1; }
                    Console.WriteLine(FormattableString.Invariant($"{place.Label}: {place.Latitude}, {place.Longitude}"));
                    var w = Weather.Current(place.Latitude, place.Longitude).GetAwaiter().GetResult();
                    Console.WriteLine(FormattableString.Invariant($"Now: {w.Temperature} °C, weather code {w.Code}, {(w.IsDay ? "day" : "night")}"));
                    return 0;
                }
                case "--theme-preview":
                    ApplicationConfiguration.Initialize(); // DPI awareness, so the screen capture lines up
                    using (var sheet = UI.ThemePreview.Capture()) sheet.Save(rest[1], System.Drawing.Imaging.ImageFormat.Png);
                    Console.WriteLine($"Wrote {rest[1]} (light and dark)");
                    return 0;
                case "--write-icon":
                    File.WriteAllBytes(rest[1], UI.Logo.Ico());
                    Console.WriteLine($"Wrote {rest[1]} ({string.Join(", ", UI.Logo.IcoSizes)} px)");
                    if (rest.Count > 2)
                    {
                        using var preview = UI.Logo.Preview();
                        preview.Save(rest[2], System.Drawing.Imaging.ImageFormat.Png);
                        Console.WriteLine($"Preview: {rest[2]}");
                    }
                    return 0;
                case "--sample-test":
                    return SampleTest();
                case "--screen-preview":
                    return ScreenPreview(rest[1]);
                case "--audio-test":
                    return AudioTest();
                case "--screen-data":
                    return ScreenData(rest.Count > 1 ? int.Parse(rest[1]) : 1);
                case "--fps-test":
                    return FpsTest(rest.Count > 1 ? int.Parse(rest[1]) : 5, rest.Count > 2 && rest[2] == "kernel");
                case "--fps-watch":
                    if (rest.Count > 3) FpsCounter.KernelPresent = ushort.Parse(rest[3]); // try another DxgKrnl event
                    return FpsWatch(uint.Parse(rest[1]), rest.Count > 2 ? int.Parse(rest[2]) : 20);
                case "--cpu-temp":
                    return CpuTempTest();
                case "--xbox":
                    return XboxReport();
                case "--xbox-light":
                    return XboxLight(rest);
                case "--xbox-light-test":
                    return XboxLightTest();
                case "--tablet-test":
                    return TabletTest();
                case "--screens":
                    foreach (var m in Displays.List()) Console.WriteLine($"{m.Name}: {(m.Active ? FormattableString.Invariant($"on, {m.Hz:0.##} Hz") : "off")} (output {m.TargetId})");
                    return 0;
                case "--show-screens":
                {
                    var slots = Displays.Numbered();
                    for (int i = 0; i < slots.Length; i++) Console.WriteLine($"screen {i + 1}: {slots[i]?.Name ?? "(not connected)"}");
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    bool ok = Displays.ShowNumbers(rest.Skip(1).Select(int.Parse).ToArray());
                    Console.WriteLine($"{(ok ? "Now showing" : "FAILED; showing")} after {sw.ElapsedMilliseconds} ms:");
                    Thread.Sleep(1500); // settled, and long enough to see
                    foreach (var m in Displays.List().Where(m => m.Active))
                        Console.WriteLine(FormattableString.Invariant(
                            $"  {m.Name,-14} at {m.X},{m.Y} size {m.Width}x{m.Height}{(m.Height > m.Width ? " (upright)" : "")}, {m.Hz:0.##} Hz{(m.X == 0 && m.Y == 0 ? ", main" : "")}"));
                    return ok ? 0 : 1;
                }
                case "--screen-keys":
                    return ScreenKeysSetup();
                case "--screen-keys-test":
                    return ScreenKeysTest();
                case "--switch-screen":
                {
                    string? name = Displays.Switch();
                    Console.WriteLine(name is null ? "Nothing to switch to" : $"Now showing {name}");
                    return name is null ? 1 : 0;
                }
                case "--history-sample":
                    if (!HistorySample.Write(rest[1])) return 1;
                    Console.WriteLine($"Wrote a sample history to {rest[1]}");
                    return 0;
                case "--history-bench":
                    return HistorySample.Bench(rest.Count > 1 ? int.Parse(rest[1]) : 30, busy: !rest.Contains("nobusy"));
                case "--busy-test":
                    return HistorySample.BusyTest();
                case "--busy-bench":
                    return HistorySample.BusyBench();
                case "--startup-check":
                    return HistorySample.StartupCheck();
                case "--endsession-test":
                    return HistorySample.EndSessionTest();
                case "--history-gaps-test":
                    return HistorySample.GapsTest();
                case "--is-game":
                    // Asks exactly what the running app asks when a window comes to the front (nothing loaded first).
                    bool isGame = Input.GameDetector.IsGamePath(rest[1], [], []);
                    Console.WriteLine($"{(isGame ? "game" : "not a game")}: {Input.GameDetector.DisplayName(rest[1])}  {rest[1]}");
                    return isGame ? 0 : 1;
                case "--games":
                    foreach (var path in Input.GameDetector.WindowsGames())
                        Console.WriteLine($"{(Input.GameDetector.IsGamePath(path, [], []) ? "game" : "not ")} {Input.GameDetector.DisplayName(path),-34} {path}");
                    return 0;
                case "--display-requests":
                {
                    // Parser self-check on a known sample, then the live state (needs admin).
                    var sample = Util.DisplayRequests.Parse(
                        "DISPLAY:\r\n[PROCESS] \\Device\\HarddiskVolume3\\Program Files\\Google\\Chrome\\Application\\chrome.exe\r\nVideo Wake Lock\r\n\r\n" +
                        "SYSTEM:\r\n[DRIVER] Realtek Audio\r\nAn audio stream is currently in use.\r\n\r\nAWAYMODE:\r\nNone.\r\n");
                    var none = Util.DisplayRequests.Parse("DISPLAY:\r\nNone.\r\n\r\nSYSTEM:\r\n[PROCESS] \\Device\\x\\spotify.exe\r\nPlaying audio\r\n");
                    bool ok = sample is ["chrome.exe"] && none.Length == 0;
                    Console.WriteLine($"parser: {(ok ? "ok" : "FAILED")}");
                    var live = Util.DisplayRequests.Read();
                    Console.WriteLine(live is null ? "live: can't read (not elevated?)" : $"live: {(live.Length == 0 ? "none" : string.Join(", ", live))}");
                    return ok && live is not null ? 0 : 1;
                }
                case "--kb-hook-test":
                    return KeyboardHookTest();
                case "--shortcut-test":
                    return ShortcutTest();
                case "--shortcuts-preview":
                    return ShortcutsPreview(rest);
                case "--shortcut-hook-test":
                    return ShortcutHookTest();
                case "--shortcut-live-test":
                    return ShortcutLiveTest();
                case "--history-repair":
                {
                    // --history-repair [DIR]. The real history only while no GearTray runs: it appends to today's perf
                    // file and rewrites daily.csv. Another folder (a copy, to see what would change) any time.
                    if (rest.Count < 2 && NotTheInstalledOnes("history")) return 1;
                    string dir = rest.Count > 1 ? rest[1] : History.DefaultDirectory;
                    if (Path.GetFullPath(dir).TrimEnd('\\').Equals(Path.GetFullPath(Path.Combine(Elevation.DataDir, "history")), StringComparison.OrdinalIgnoreCase)
                        && OtherGearTrayRunning("it writes to the same files"))
                        return 1;
                    double link = NetworkSpeed.CurrentLinkMbs();
                    Console.WriteLine($"Network link now: {link * 8:0} Mbit/s; network readings over {NetSane.MaxMbs(link):0} MB/s count as garbage");
                    var report = History.Repair(dir, link);
                    Console.WriteLine(report.Count == 0 ? "Nothing to repair" : string.Join(Environment.NewLine, report));
                    return 0;
                }
                case "--history-repair-test":
                {
                    // A day with one garbage GPU minute, as on 2026-12-01: blanked, and its daily row worked out again.
                    // A new folder with a random name: an elevated run must not use one another program put there first.
                    string dir = Directory.CreateTempSubdirectory("geartray-repair-test-").FullName;
                    bool ok = true;
                    void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }
                    try
                    {
                        string head = "time,seconds,game,cpu,gpu,gpu_max,gpu_temp,gpu_temp_max,gpu_power_w,fps";
                        File.WriteAllText(Path.Combine(dir, "perf-2026-12-01.csv"), head + "\n" +
                            "2026-12-01 16:34:00,60,,5,4.6,10,34,36,36.5,\n" +
                            "2026-12-01 16:35:00,60,,5,15257529.6,686588744,186441.7,8388369,95404.3,\n" +
                            "2026-12-01 16:36:00,60,,5,3.8,8,34.6,37,26,\n");
                        File.WriteAllText(Path.Combine(dir, "daily.csv"), History.DailyHeader + "\n" +
                            "2026-11-30,3.22,26,1,5.5,75,16.1,77,61.8,171.3,3.69,0.06\n" +
                            "2026-12-01,0.05,0,0,5,,98091.1,8388369,637.9,,0,0\n");
                        // The network glitch, as on 2026-12-02 (2.5 Gbit/s link): a wake at 18:43:46, a 16-second minute at
                        // 9,282 MB/s, then nothing; a wake late in a minute with the spike in the next one; a real download
                        // (not after a wake) and a little real traffic after a wake, which stay.
                        string netHead = "time,seconds,game,cpu,down_mbs,up_mbs";
                        File.WriteAllText(Path.Combine(dir, "perf-2026-12-02.csv"), netHead + "\n" +
                            "2026-12-02 18:12:00,60,,16,117.2,6.4\n" +          // real: a big download at full speed
                            "2026-12-02 18:30:00,46,,3,0.2,0\n" +
                            "2026-12-02 18:43:00,16,,12.5,9282,489.5\n" +       // wake glitch, also faster than the link
                            "2026-12-02 18:44:00,60,,2.9,0.3,0\n" +
                            "2026-12-02 19:17:00,2,,1,0,0\n" +                  // wake at 19:17:59 …
                            "2026-12-02 19:18:00,60,,3,70.8,2.1\n" +            // … its spike in the next minute
                            "2026-12-02 19:19:00,60,,3,0.4,0\n" +
                            "2026-12-02 20:00:00,55,,2,0.8,0\n");               // wake at 20:00:05: a little real traffic
                        File.WriteAllText(Path.Combine(dir, "events-2026-12.csv"), History.EventHeader + "\n" +
                            "2026-12-02 18:43:46,power,wake\n2026-12-02 19:17:59,power,wake\n2026-12-02 20:00:05,power,wake\n");
                        File.AppendAllText(Path.Combine(dir, "daily.csv"), "2026-12-02,1.22,0,0,9,,6.7,40,23.7,,297.97,15.69\n");

                        var report = History.Repair(dir, 2500 / 8.0);
                        var perf = File.ReadAllLines(Path.Combine(dir, "perf-2026-12-01.csv"));
                        var daily = File.ReadAllLines(Path.Combine(dir, "daily.csv"));
                        Check(perf[2] == "2026-12-01 16:35:00,60,,5,,,,,,", $"the garbage minute is blanked, the rest kept ({perf[2]})");
                        Check(perf[1].EndsWith("36.5,") && perf[3].EndsWith("26,"), "the good minutes are untouched");
                        Check(daily[1].StartsWith("2026-11-30,3.22"), "other days' rows are untouched");
                        Check(daily[2] == "2026-12-01,0.05,0,0,5,,4.2,37,31.2,,0,0", $"the day's row is worked out again ({daily[2]})");
                        var net = File.ReadAllLines(Path.Combine(dir, "perf-2026-12-02.csv"));
                        Check(net[3] == "2026-12-02 18:43:00,16,,12.5,,", $"the wake spike is blanked ({net[3]})");
                        Check(net[6] == "2026-12-02 19:18:00,60,,3,,", $"a spike in the minute after a wake is blanked ({net[6]})");
                        Check(net[1].EndsWith(",117.2,6.4") && net[4].EndsWith(",0.3,0") && net[8].EndsWith(",0.8,0"),
                            "a real download and real traffic after a wake are kept");
                        string day2 = daily.Single(l => l.StartsWith("2026-12-02,"));
                        Check(day2.EndsWith(",7.13,0.38"), $"the day's network total is worked out again ({day2})");
                        Check(History.Repair(dir, 2500 / 8.0).Count == 0, "a second run finds nothing");
                        Check(NetSane.Mbs(9282, 2500 / 8.0) == false && NetSane.Mbs(300, 2500 / 8.0) && NetSane.Mbs(1100, 0),
                            "the live check turns away 9,282 MB/s on a 2.5 Gbit/s link, keeps 300 MB/s, and allows 10 Gbit/s when the link is unknown");
                        Console.WriteLine(string.Join(Environment.NewLine, report.Select(r => "  " + r)));
                    }
                    finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
                    return ok ? 0 : 1;
                }
                case "--add-screen-macro":
                {
                    // --add-screen-macro both|switch VK NAME: adds a screen macro to the settings (while GearTray is
                    // stopped, so its next start reads it), unless the key already starts one.
                    bool both = rest[1] == "both";
                    int vk = Convert.ToInt32(rest[2], 16);
                    string name = string.Join(' ', rest.Skip(3));
                    if (NotTheInstalledOnes("settings") || OtherGearTrayRunning("it would save its own settings over this change")) return 1;
                    var s = SettingsStore.Load<AppSettings>();
                    var macros = s.KeyboardFeatures.Macros;
                    if (macros.FirstOrDefault(m => m.TriggerVk == vk && !m.Ctrl && !m.Shift && !m.Alt) is { } taken)
                    {
                        Console.WriteLine($"{Input.KeyNames.Name(vk)} already starts \"{taken.Name}\": nothing changed");
                        return 1;
                    }
                    macros.Add(new Input.Macro { Name = name, TriggerVk = vk, BothScreens = both, SwitchScreen = !both });
                    if (!SettingsStore.Save(s)) { Console.WriteLine($"{SettingsStore.FilePath} couldn't be written: nothing changed"); return 1; }
                    Console.WriteLine($"Added to {SettingsStore.FilePath}. Macros now: {string.Join("; ", macros)}");
                    return 0;
                }
                case "--recovery-test":
                    return RecoveryTest();
                case "--export-settings":
                case "--import-settings":
                    if (rest.Count < 2) return Usage(cmd);
                    return SettingsFile(cmd == "--import-settings", Path.GetFullPath(rest[1]));
                case "--status":
                    return Status(json: rest.Count > 1 && rest[1].Equals("json", StringComparison.OrdinalIgnoreCase));
                case "--self-test":
                    return SelfTest();
                case "--setting":
                    return Setting(rest.Count > 1 ? rest[1] : null, rest.Count > 2 ? string.Join(" ", rest.Skip(2)) : null);
                case "--settings-test":
                {
                    // A broken settings file: set aside (not overwritten), the last start's copy used, the user told.
                    string dir = Directory.CreateTempSubdirectory("geartray-settings-test-").FullName; // random name, see --history-repair-test
                    bool ok = true;
                    void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }
                    try
                    {
                        SettingsStore.UseFolderForTest(dir);
                        var s = new AppSettings { LowBatteryPercent = 17 };
                        SettingsStore.Save(s);
                        var loaded = SettingsStore.Load<AppSettings>();             // a good start: keeps the .bak copy
                        Check(loaded.LowBatteryPercent == 17 && File.Exists(Path.Combine(dir, "settings.json.bak")), "a good file loads and is backed up");
                        File.WriteAllText(Path.Combine(dir, "settings.json"), "{ \"LowBatteryPercent\": 4");   // cut short
                        loaded = SettingsStore.Load<AppSettings>();
                        Check(loaded.LowBatteryPercent == 17, $"a broken file: the backup's settings are used ({loaded.LowBatteryPercent})");
                        Check(Directory.GetFiles(dir, "settings.unreadable-*.json").Length == 1, "the broken file was set aside, not overwritten");
                        Check(SettingsStore.LoadProblem is not null, "the tray gets a message for the user");
                        SettingsStore.UseFolderForTest(dir);
                        File.WriteAllText(Path.Combine(dir, "settings.json"), "garbage");
                        File.Delete(Path.Combine(dir, "settings.json.bak"));
                        loaded = SettingsStore.Load<AppSettings>();
                        Check(loaded.LowBatteryPercent == new AppSettings().LowBatteryPercent && SettingsStore.LoadProblem is not null, "broken and no backup: defaults, and the user is told");

                        // Export and Import (General tab): a file of the user's own, the same JSON as settings.json.
                        string file = Path.Combine(dir, "my settings.json");
                        var mine = new AppSettings { LowBatteryPercent = 23 };
                        mine.Tablet.LeftHanded = true;
                        mine.HeadsetScreen.WeatherPlace = "Reykjavik";
                        SettingsStore.Export(mine, file);
                        var back = SettingsStore.Import<AppSettings>(file);
                        Check(back.LowBatteryPercent == 23 && back.Tablet.LeftHanded && back.HeadsetScreen.WeatherPlace == "Reykjavik",
                              "exported settings import back the same");
                        File.Copy(file, Path.Combine(dir, "settings.json"), overwrite: true);
                        SettingsStore.UseFolderForTest(dir);
                        Check(SettingsStore.Load<AppSettings>().LowBatteryPercent == 23, "an exported file works as settings.json");
                        string Refused(string json)
                        {
                            File.WriteAllText(file, json);
                            try { SettingsStore.Import<AppSettings>(file); return "imported"; }
                            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException) { return "refused"; }
                        }
                        Check(Refused("{ \"name\": \"some other program\", \"version\": 3 }") == "refused", "another program's JSON file is refused");
                        Check(Refused("[1, 2, 3]") == "refused", "JSON that isn't an object is refused");
                        Check(Refused("not json at all") == "refused", "a file that isn't JSON is refused");
                        Check(Refused("{ \"LowBatteryPercent\": 31 }") == "imported", "a settings file with only some settings imports (the rest default)");
                        Check(Refused("{ \"keyboard\": \"qwerty\" }") == "refused", "names are read as they're spelled, so another spelling isn't GearTray's");

                        // Values nothing can be done with: put right one by one, the rest of the file kept.
                        File.WriteAllText(file, """
                            { "HiddenSections": null, "History": null, "TrayBattery": 99, "LowBatteryPercent": 4000, "LightsOff": true,
                              "Keyboard": { "Configured": true, "Color": "00FF00", "Color2": "zzz", "Brightness": -5, "CustomColors": ["FF0000", null, "nope", "00FF00"] },
                              "HeadsetScreen": { "WeatherPlace": null, "PingHost": "nas" }, "Tablet": { "Screen": null, "LowerButton": 77 },
                              "ProgramProfiles": [null, { "Name": null, "Programs": null, "MouseProfile": 9, "KeyboardLighting": { "Color": "red-ish" } }],
                              "KeyboardFeatures": { "Shortcuts": { "x": null }, "Remaps": [null, { "From": 20, "To": 999 }], "ExtraGames": ["a.exe", null],
                                "Macros": [null, { "Name": "Kept", "TriggerVk": 19, "Text": "hello", "Steps": null }] } }
                            """);
                        var r = SettingsStore.Import<AppSettings>(file, out var fixes);
                        foreach (var fix in fixes) Console.WriteLine($"  {fix}");
                        Check(r.HiddenSections is { Count: 0 } && r.History is { Enabled: true } && r.HeadsetScreen.WeatherPlace == "", "null where a list, a group or a text belongs: the default");
                        Check(r.TrayBattery == TrayBatterySource.Lowest && r.Tablet.LowerButton == Input.PenButtonAction.RightClick, "a choice that doesn't exist: the default");
                        Check(r.LowBatteryPercent == 50 && r.Keyboard.Brightness == 0 && r.ProgramProfiles[0].MouseProfile == 5 && r.KeyboardFeatures.Remaps[0].To == 255, "a number out of range: the nearest one in it");
                        Check(r.Keyboard.Color == "#FF0000" && r.Keyboard.Color2 == "#000000" && r.ProgramProfiles[0].KeyboardLighting!.Color == "#FF0000"
                              && r.Keyboard.CustomColors.SequenceEqual(["FF0000", "000000", "000000", "00FF00"]), "a colour that isn't one: the default, and a key's goes dark in its own place");
                        Check(r.KeyboardFeatures.Macros is [{ Name: "Kept", Text: "hello", Steps.Count: 0 }] && r.KeyboardFeatures.Remaps.Count == 1 && r.ProgramProfiles.Count == 1
                              && r.KeyboardFeatures.ExtraGames.Count == 1 && r.KeyboardFeatures.Shortcuts.Count == 0, "empty list entries go, the others stay");
                        Check(r.LightsOff && r.Keyboard.Configured && r.HeadsetScreen.PingHost == "nas" && r.Tablet.Screen is null, "what was fine is as it was");
                        r.Keyboard.ToLighting(); r.Keyboard.CustomFrame(); _ = r.IsHidden("x"); // what used to end GearTray at its start
                        Check(SettingsRepair.Run(r).Count == 0 && SettingsRepair.Run(new AppSettings()).Count == 0, "repaired settings, and the defaults, need no repair");
                        File.Copy(file, Path.Combine(dir, "settings.json"), overwrite: true);
                        SettingsStore.UseFolderForTest(dir);
                        Check(SettingsStore.Load<AppSettings>().KeyboardFeatures.Macros.Count == 1 && SettingsStore.LoadProblem is null, "GearTray starts with such a file");
                        r.KeyboardFeatures.Macros.Add(new Input.Macro { Name = "Long", TriggerVk = 0x70, Text = new string('x', 5000) + "the end" });
                        Check(UI.ImportForm.KeysIn(r) is { Count: 3 } keys && keys[0].Contains("types “hello”") && keys[1].Contains("the end") && !keys[1].Contains('…'), "an import shows everything it would type and press, whole");
                        string before = File.ReadAllText(file);
                        SettingsStore.Export(mine, file);
                        Check(File.ReadAllText(file) != before && Directory.GetFiles(dir, "*.tmp").Length == 0, "an export leaves no temporary file");
                    }
                    finally
                    {
                        SettingsStore.UseFolderForTest(null); // back to the real file for the commands after this one
                        try { Directory.Delete(dir, true); } catch (Exception) { }
                    }
                    return ok ? 0 : 1;
                }
                case "--switch-notice-preview":
                {
                    // The "keep this screen?" notice in the light and the dark look, side by side.
                    ApplicationConfiguration.Initialize();
                    var shots = new List<Bitmap>();
                    foreach (bool dark in new[] { false, true })
                    {
                        UI.Theme.Set(dark);
                        using var n = new UI.KeepScreenNotice("AG322QWG4", 0, null);
                        shots.Add(n.Render());
                    }
                    int w = shots.Sum(b => b.Width) + 3 * 24, h = shots.Max(b => b.Height) + 48;
                    using var sheet = new Bitmap(w, h);
                    using (var g = Graphics.FromImage(sheet))
                    {
                        g.Clear(Color.FromArgb(0x5A, 0x6B, 0x7C)); // a desktop-ish background
                        int x = 24;
                        foreach (var b in shots) { g.DrawImage(b, x, 24); x += b.Width + 24; }
                    }
                    sheet.Save(rest[1]);
                    foreach (var b in shots) b.Dispose();
                    Console.WriteLine($"Wrote {rest[1]}");
                    return 0;
                }
                case "--hardware":
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    foreach (var (k, v) in HardwareInventory.Collect([])) Console.WriteLine($"{k}: {v}");
                    Console.WriteLine($"(hardware list: {sw.ElapsedMilliseconds} ms)");
                    sw.Restart();
                    foreach (var d in DiskHealth.Read()) Console.WriteLine(d);
                    Console.WriteLine($"(disks: {sw.ElapsedMilliseconds} ms)");
                    sw.Restart();
                    int n = 0;
                    WindowsProblems.Read(DateTime.Now.AddDays(-30), (t, kind, text) => { n++; Console.WriteLine($"{t:yyyy-MM-dd HH:mm} [{kind}] {text}"); },
                        path => Input.GameDetector.IsGamePath(path, [], []));
                    Console.WriteLine($"(Windows event log, 30 days: {n} entries, {sw.ElapsedMilliseconds} ms)");
                    sw.Restart();
                    n = 0;
                    WindowsProblems.ReadDefender(DateTime.Now.AddDays(-30), (t, kind, text) =>
                        { n++; Console.WriteLine($"{t:yyyy-MM-dd HH:mm:ss} [{kind}{(WindowsProblems.IsSecurityAlert(text) ? "" : ", fine")}] {text}"); });
                    Console.WriteLine($"(Defender's log, 30 days: {n} entries, {sw.ElapsedMilliseconds} ms)");
                    sw.Restart();
                    WindowsProblems.ReadDefender(DateTime.Now.AddHours(-1), (_, _, _) => { });
                    Console.WriteLine($"(Defender's log, the last hour as the hourly upkeep reads it: {sw.ElapsedMilliseconds} ms)");
                    return 0;
                }
            }

            // Unknown here means unknown: said before the devices are opened, not after.
            if (!DeviceCommands.Contains(cmd)) return Usage(cmd);
            // Only the tablet's own commands may switch it to the data mode they read; the others leave it as it is.
            WacomIntuos.MaySetDataMode = cmd is "--tablet" or "--tablet-drive";
            using var mgr = CreateManager();
            mgr.RescanAsync().GetAwaiter().GetResult();
            return cmd switch
            {
                "--probe" => Probe(mgr),
                "--mouse" => MouseCmd(mgr, rest),
                "--mouse-light" => MouseLight(mgr, rest),
                "--kb-light" => KbLight(mgr, rest),
                "--kb-gamemode" => mgr.Run(() =>
                {
                    Keyboard(mgr).SetGameMode(rest[1] == "on");
                    Console.WriteLine($"Game mode now {(Keyboard(mgr).GetGameMode() ? "on" : "off")}");
                    return 0;
                }),
                "--headset" => HeadsetCmd(mgr, rest),
                "--kb-polling" => mgr.Run(() => { Console.WriteLine($"Keyboard polling rate: {Keyboard(mgr).GetPollingRate()?.ToString() ?? "not supported"}"); return 0; }),
                "--kb-frame-test" => FrameTest(mgr, rest.Count > 1 ? int.Parse(rest[1]) : 4),
                "--kb-effect-test" => EffectTest(mgr, rest),
                "--screen-test" => ScreenTest(mgr, rest.Count > 1 ? int.Parse(rest[1]) : 6),
                "--mouse-button-test" => MouseButtonTest(mgr),
                "--kb-keys-test" => KeysTest(mgr, rest.Count > 1 ? int.Parse(rest[1]) : 8),
                "--kb-exit-test" => ExitFramesTest(mgr),
                "--screen-speed" => ScreenSpeed(mgr),
                "--tablet" => TabletCmd(mgr, rest.Count > 1 ? int.Parse(rest[1]) : 10),
                "--tablet-drive" => TabletDrive(mgr, rest.Count > 1 ? int.Parse(rest[1]) : 30),
                _ => Usage(cmd),
            };
        }
        catch (Exception ex)
        {
            Log.Error($"{cmd} failed", ex);
            return 1;
        }
    }

    /// <summary>The commands that work on the devices (RunOne opens them first); keep in step with its last switch.</summary>
    private static readonly string[] DeviceCommands =
        ["--probe", "--mouse", "--mouse-light", "--kb-light", "--kb-gamemode", "--headset", "--kb-polling", "--kb-frame-test", "--kb-effect-test",
         "--screen-test", "--mouse-button-test", "--kb-keys-test", "--kb-exit-test", "--screen-speed", "--tablet", "--tablet-drive"];

    private static DeviceManager CreateManager() => DeviceManager.CreateDefault();

    /// <summary>An unknown command (also from Program, so a mistyped one never starts the tray): exit code 2.</summary>
    internal static int Usage(string? cmd = null)
    {
        Console.WriteLine($"Unknown command{(cmd is null ? "" : $" \"{cmd}\"")}. --help lists them.");
        return 2;
    }

    /// <summary>Without admin rights a command works on %APPDATA%\GearTray, which the installed GearTray never reads: say so instead.</summary>
    private static bool NotTheInstalledOnes(string what)
    {
        if (Elevation.IsAdmin || !File.Exists(Elevation.InstalledExe)) return false;
        Console.WriteLine($"The installed GearTray's {what} can only be changed from a command line with admin rights (run it as administrator). Nothing changed.");
        return true;
    }

    /// <summary>
    /// Commands that change settings.json refuse while another GearTray runs: it keeps its own copy of the settings and
    /// would write that over the change at its next save.
    /// </summary>
    private static bool OtherGearTrayRunning(string why)
    {
        int self = Environment.ProcessId;
        var others = System.Diagnostics.Process.GetProcessesByName("GearTray");
        bool running = others.Any(p => p.Id != self);
        foreach (var p in others) p.Dispose();
        if (running) Console.WriteLine($"GearTray is running: exit it first ({why})");
        return running;
    }

    /// <summary>
    /// Leaving per-key frame mode through GearTray's own Apply: from an all-pink frame to green (the startup path, live
    /// only), then from pink to Wave (the settings window's path, live and stored). Whoever watches sees which worked.
    /// </summary>
    private static int ExitFramesTest(DeviceManager mgr) => mgr.Run(() =>
    {
        var kb = Keyboard(mgr);
        var pink = Enumerable.Range(0, RazerHuntsmanElite.MatrixRows * RazerHuntsmanElite.MatrixCols)
            .SelectMany(_ => new byte[] { 255, 0, 150 }).ToArray();
        Console.WriteLine($"Active onboard profile: {kb.ActiveProfile()}");
        (string Name, Action Try)[] tries =
        [
            ("GREEN: Apply static green, live only", () => kb.Apply(new KeyboardLighting(KeyboardEffect.Static, Color.Lime, 100), persist: false)),
            ("WAVE: Apply wave left to right, live and saved", () => kb.Apply(new KeyboardLighting(KeyboardEffect.Wave, Color.White, 100), persist: true)),
        ];
        try
        {
            foreach (var (name, attempt) in tries)
            {
                kb.SendFrame(pink);
                Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} pink frame");
                Thread.Sleep(2500);
                attempt();
                Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {name}");
                Thread.Sleep(4000);
            }
        }
        finally { RestoreKeyboardLook(kb, store: true); } // Wave was saved in the keyboard: save the user's look over it
        return 0;
    });

    /// <summary>
    /// After a keyboard test: the look from the saved settings back on the keyboard, the way the tray puts it there at
    /// startup (TrayContext.ApplyKeyboardLook). store: also save it in the keyboard, for a test that saved its own look
    /// there. A software effect (ambient, sound meter, ripple without the keyboard's own) needs the running tray: its
    /// color is shown steady instead, and said so. Run it on the device thread.
    /// </summary>
    private static void RestoreKeyboardLook(RazerHuntsmanElite kb, bool store)
    {
        // Read only: Load would make a backup copy or set an unreadable file aside, next to the installed GearTray's.
        var settings = SettingsStore.Peek<AppSettings>() ?? new AppSettings();
        var cfg = settings.Keyboard;
        var look = settings.LightsOff ? new KeyboardLighting(KeyboardEffect.Off, Color.Black, 0) : cfg.ToLighting();
        if (!settings.LightsOff && !cfg.Configured)
            Console.WriteLine("Keyboard lighting was never set in GearTray: putting back the keyboard's own default (spectrum)");
        if (look.Effect == KeyboardEffect.Ripple && kb.HardwareRipple)
        {
            kb.ApplyHardwareRipple(look.Color, look.Brightness, store);
            Console.WriteLine("Keyboard back to the saved look: the keyboard's own ripple");
            return;
        }
        if (look.Effect == KeyboardEffect.Custom)
        {
            double k = Math.Clamp(look.Brightness, 0, 100) / 100.0;
            kb.SendFrame(cfg.CustomFrame().Select(b => (byte)Math.Round(b * k)).ToArray());
            Console.WriteLine("Keyboard back to the saved per-key colors" + (store ? " (live only: the keyboard can't store them)" : ""));
            return;
        }
        if (look.IsSoftware)
        {
            Console.WriteLine($"The saved look ({look.Effect}) is run by the tray, not here: showing its color steady until GearTray starts it again");
            look = new KeyboardLighting(KeyboardEffect.Static, look.Color, look.Brightness);
        }
        kb.Apply(look, store);
        Console.WriteLine($"Keyboard back to: {look.Effect}{(look.Effect == KeyboardEffect.Off ? "" : $", {look.Brightness}%")}{(store ? ", saved in the keyboard" : "")}");
    }

    private static int XboxReport()
    {
        var pnp = PnpDevices.XboxDevices();
        Console.WriteLine($"Windows devices: {(pnp.Count > 0 ? string.Join(" · ", pnp) : "none")}");
        foreach (int s in XInput.ConnectedSlots())
        {
            string ids = XInput.GetIds(s) is (var vid, var pid) ? $"{vid:X4}:{pid:X4}" : "n/a";
            Console.WriteLine($"XInput slot {s}: {XInput.Describe(s)}; ids {ids}; battery {XInput.GetBattery(s)}");
            Console.WriteLine($"   state {XInput.GetState(s)}");
        }
        var gip = XboxGip.Devices(fresh: true);
        Console.WriteLine(gip.Count == 0 ? "XboxGIP: no devices" : "XboxGIP devices:");
        foreach (var d in gip) Console.WriteLine($"   {d}  {PnpDevices.XboxModel(d.ProductId)}");
        return 0;
    }

    private static int XboxLight(List<string> rest)
    {
        var mode = rest.Count > 1 ? Enum.Parse<XboxLedMode>(rest[1], ignoreCase: true) : XboxLedMode.On;
        int level = rest.Count > 2 ? int.Parse(rest[2], CultureInfo.InvariantCulture) : XboxGip.DefaultBrightness;
        int n = XboxGip.SetLight(mode, level);
        Console.WriteLine(n < 0 ? "XboxGIP isn't available." : $"Xbox button {mode} {level}: {n} controller(s) took it.");
        return n > 0 ? 0 : 1;
    }

    /// <summary>Brightest, very dim, slow fade, then Windows' own level again, 3 s each, for watching the Xbox button.</summary>
    private static int XboxLightTest()
    {
        foreach (var d in XboxGip.Devices(fresh: true)) Console.WriteLine($"GIP device {d}");
        (XboxLedMode Mode, int Level, string Text)[] steps =
        [
            (XboxLedMode.On, XboxGip.MaxBrightness, "brightest"),
            (XboxLedMode.On, 2, "very dim"),
            (XboxLedMode.FadeSlow, XboxGip.MaxBrightness, "slow fade"),
            (XboxLedMode.On, XboxGip.DefaultBrightness, "Windows' level again"),
        ];
        int result = 0;
        for (int i = 0; i < steps.Length; i++)
        {
            var (mode, level, text) = steps[i];
            int n = XboxGip.SetLight(mode, level);
            Console.WriteLine($"Xbox button: {text} ({mode} {level}) -> {(n < 0 ? "no XboxGIP driver" : $"{n} controller(s)")}");
            if (n <= 0) result = 1;
            if (i < steps.Length - 1) Thread.Sleep(3000);
        }
        return result;
    }

    /// <summary>
    /// The tablet's details, then what it reports for some seconds: the pen (at most 5 lines a second, plus every
    /// change of range, tip or button), the ExpressKeys and the battery. Only reads: the cursor doesn't move.
    /// </summary>
    private static int TabletCmd(DeviceManager mgr, int seconds)
    {
        var t = mgr.Get<WacomIntuos>();
        if (t is not { Connected: true })
        {
            Console.WriteLine("No Wacom Intuos connected" + (t?.Problem is { } p ? $": {p}" : " (by USB cable)"));
            return 1;
        }
        Console.WriteLine($"{t.Detail}, active area {t.AreaText} ({t.MaxX} x {t.MaxY}), data mode {t.DataMode?.ToString() ?? "unknown"}, " +
                          $"Wacom's driver {(WacomIntuos.WacomDriverInstalled ? "installed" : "not installed")}");
        var gate = new object();
        int reports = 0, tipDowns = 0;
        long lastLine = 0;
        PenSample last = default;
        void OnPen(PenSample s)
        {
            lock (gate)
            {
                reports++;
                if (s.Tip && !last.Tip) tipDowns++;
                long now = Environment.TickCount64;
                bool change = s.InRange != last.InRange || s.Tip != last.Tip || s.LowerButton != last.LowerButton || s.UpperButton != last.UpperButton;
                if (change || now - lastLine >= 200)
                {
                    lastLine = now;
                    Console.WriteLine(!s.InRange ? $"{DateTime.Now:HH:mm:ss.fff} pen out of range"
                        : $"{DateTime.Now:HH:mm:ss.fff} pen x {s.X,5} y {s.Y,5} pressure {s.Pressure,4} distance {s.Distance,2}" +
                          $"{(s.Tip ? " TIP" : "")}{(s.LowerButton ? " LOWER" : "")}{(s.UpperButton ? " UPPER" : "")}");
                }
                last = s;
            }
        }
        void OnKeys(int k) => Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} ExpressKeys held: {(k == 0 ? "none" : string.Join(", ", Enumerable.Range(0, 4).Where(i => (k & 1 << i) != 0).Select(i => i + 1)))}");
        void OnBattery() => Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} battery {Fmt(t.ReadBattery())}");
        t.Pen += OnPen;
        t.ExpressKeysChanged += OnKeys;
        t.BatteryChanged += OnBattery;
        Console.WriteLine($"Listening for {seconds} s: hover over the tablet, touch it, press the pen's buttons and the ExpressKeys.");
        try { Thread.Sleep(TimeSpan.FromSeconds(seconds)); }
        finally
        {
            t.Pen -= OnPen;
            t.ExpressKeysChanged -= OnKeys;
            t.BatteryChanged -= OnBattery;
        }
        lock (gate) Console.WriteLine($"{reports} pen reports ({reports / Math.Max(1, seconds)} a second), {tipDowns} touches; battery {Fmt(t.ReadBattery())}");
        return 0;
    }

    /// <summary>
    /// What --self-test runs: the checks that need no device and no admin rights, type nothing, show nothing on screen
    /// and write only into temp folders, so they can run any time, also next to the installed GearTray. Checks that need
    /// hardware, type keys or flash the screen stay separate (see the README's command list).
    /// </summary>
    private static readonly (string Command, string What)[] SelfTests =
    [
        ("--clean-start-test", "the clean start: variables, the logon task, rights"),
        ("--settings-test", "settings file: broken files and values, backup, export, import"),
        ("--tablet-test", "tablet: pen reports and the tablet-to-screen mapping"),
        ("--screen-keys-test", "screen keys: held keys, numbering, closing gaps"),
        ("--shortcut-test", "the Shortcuts list and the key handling"),
        ("--busy-test", "what was busy, memory nearly full, the startup list's rules"),
        ("--history-gaps-test", "history: locked files, crashes, sleep"),
        ("--history-repair-test", "history repair on a made-up history"),
        ("--endsession-test", "history saved when Windows shuts down"),
        ("--ambient-test", "Ambient: the picture of a turned screen"),
        ("--audio-test", "the audio meter reads the playback device"),
        ("--sound-test", "sound follows the headset: when, and between which outputs"),
        ("--backup-test", "backups: copies, a second folder, and putting settings, mouse and headset back"),
        ("--update-test", "which .NET and firmware are newer, and answers that aren't the lists"),
        ("--pc-test", "Windows' settings changed and put back on a stand-in, what stands out, before and after"),
        ("--hdr-test", "HDR in games on a stand-in: when it's on, which games are there, what the stores say"),
    ];

    /// <summary>
    /// --self-test: each check in a process of its own (a check that hangs or crashes can't take the others along, and
    /// none sees another's leftovers), each with a time limit; a line per check and a summary. Exit code 0: all passed.
    /// </summary>
    private static int SelfTest()
    {
        string dir = Directory.CreateTempSubdirectory("geartray-self-test-").FullName;
        // Run as GearTray.exe, or as "dotnet GearTray.dll" from a build folder: then the dll goes first.
        string exe = Environment.ProcessPath!;
        string prefix = Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? $"\"{Path.Combine(AppContext.BaseDirectory, "GearTray.dll")}\" " : "";
        Console.WriteLine($"GearTray {Application.ProductVersion}: {SelfTests.Length} offline checks");
        int failed = 0;
        var all = System.Diagnostics.Stopwatch.StartNew();
        foreach (var (command, what) in SelfTests)
        {
            string output = Path.Combine(dir, command.TrimStart('-') + ".txt");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, $"{prefix}{command} --out \"{output}\"")
                { UseShellExecute = false, CreateNoWindow = true })!;
            bool ended = p.WaitForExit(180_000);
            if (!ended) try { p.Kill(entireProcessTree: true); } catch (Exception) { }
            bool ok = ended && p.ExitCode == 0;
            if (!ok) failed++;
            string why = !ended ? ", stopped after 180 s" : ok ? "" : $", exit code {p.ExitCode}";
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {command,-22} {what} ({watch.Elapsed.TotalSeconds:0.0} s{why})");
            if (!ok && File.Exists(output))
                foreach (string line in File.ReadLines(output).Where(l => l.Trim().Length > 0).TakeLast(15))
                    Console.WriteLine("        " + line);
        }
        if (failed == 0)
        {
            Console.WriteLine($"All {SelfTests.Length} checks passed ({all.Elapsed.TotalSeconds:0} s).");
            try { Directory.Delete(dir, recursive: true); } catch (Exception) { }
            return 0;
        }
        Console.WriteLine($"{failed} of {SelfTests.Length} checks failed; each check's whole output is in {dir}.");
        return 1;
    }

    private static readonly System.Text.Json.JsonSerializerOptions ShowJson = new()
        { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// --setting: the settings window's settings without the window. No name: every setting and its value. A name, as
    /// settings.json has it (dots between levels, a number for a list item: Tablet.LeftHanded,
    /// KeyboardFeatures.Macros.0.Name; any case): its value. A name and a value: the change, handed to the running
    /// GearTray as an import, so it restarts with it. Reading needs no admin rights (you may read the saved
    /// settings); a change to an elevated GearTray needs an elevated command line, as --import-settings does.
    /// </summary>
    private static int Setting(string? name, string? value)
    {
        string installed = Path.Combine(Elevation.DataDir, "settings.json"), user = Path.Combine(Log.UserDirectory, "settings.json");
        string source = File.Exists(installed) ? installed : SettingsStore.FilePath;
        if (value is not null)
        {
            // A change goes to the running GearTray, so it has to start from that one's settings: without admin rights it
            // has its own, and the installed one's would replace them all.
            int answer = UI.DeviceChangeWindow.RequestStatus(out _);
            if (answer == UI.DeviceChangeWindow.StatusInDataFolder) source = installed;
            else if (answer == UI.DeviceChangeWindow.StatusInUserFolder) source = user;
        }
        System.Text.Json.Nodes.JsonNode Read() => System.Text.Json.Nodes.JsonNode.Parse(
            File.Exists(source) ? File.ReadAllText(source) : SettingsStore.ToJson(new AppSettings()))!;
        var root = Read();

        if (name is null)
        {
            Console.WriteLine($"Settings in {(File.Exists(source) ? source : "GearTray's defaults (nothing saved yet)")}:");
            foreach (var (path, text) in SettingLeaves(root, "")) Console.WriteLine($"  {path} = {text}");
            return 0;
        }
        if (!FindSetting(root, name, out var parent, out string key, out var node, out string full))
        {
            Console.WriteLine($"There's no setting {name}. \"--setting\" alone lists them all.");
            return 1;
        }
        if (value is null)
        {
            Console.WriteLine(node is System.Text.Json.Nodes.JsonObject or System.Text.Json.Nodes.JsonArray
                ? $"{full} =\n{node.ToJsonString(ShowJson)}" : $"{full} = {ShowSetting(node)}");
            return 0;
        }

        // The new value, taken the way the setting is kept: text stays text (no quotes needed), the rest is JSON.
        System.Text.Json.Nodes.JsonNode? next;
        if (value == "null") next = null;
        else if (node?.GetValueKind() == System.Text.Json.JsonValueKind.String) next = System.Text.Json.Nodes.JsonValue.Create(value);
        else
        {
            try { next = System.Text.Json.Nodes.JsonNode.Parse(value); }
            catch (System.Text.Json.JsonException) { next = System.Text.Json.Nodes.JsonValue.Create(value); }
        }
        string before = ShowSetting(node);
        if (parent is System.Text.Json.Nodes.JsonObject obj) obj[key] = next;
        else ((System.Text.Json.Nodes.JsonArray)parent)[int.Parse(key, CultureInfo.InvariantCulture)] = next;

        // The running GearTray reads this file after it's checked here. With admin rights it must not lie in %TEMP%, where
        // any program of the user could change it in between (a macro in it would be typed with admin rights).
        string? temp = Elevation.IsAdmin ? null : Directory.CreateTempSubdirectory("geartray-setting-").FullName;
        string changed = Path.Combine(temp ?? Directory.CreateDirectory(Elevation.DataDir).FullName, $"change-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(changed, root.ToJsonString(ShowJson));
            try
            {
                SettingsStore.Import<AppSettings>(changed, out var fixes);
                if (fixes.FirstOrDefault(f => f.Setting == full || f.Setting.StartsWith(full + ".", StringComparison.Ordinal)) is { } fix)
                {
                    Console.WriteLine($"{fix.Setting} {fix.Wrong}. Nothing changed: {full} is still {before}.");
                    return 1;
                }
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException)
            {
                string takes = node?.GetValueKind() switch
                {
                    System.Text.Json.JsonValueKind.Number => "a number",
                    System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False => "true or false",
                    System.Text.Json.JsonValueKind.String => "text (one of its known values, if it has a fixed set)",
                    System.Text.Json.JsonValueKind.Object => "a group of settings, as JSON",
                    System.Text.Json.JsonValueKind.Array => "a list, as JSON",
                    _ => "another kind of value",
                };
                Console.WriteLine($"\"{value}\" doesn't fit {full}: it takes {takes} (it's {before} now).");
                return 1;
            }
            Console.WriteLine($"Asking GearTray to change {full} from {before} to {ShowSetting(next)}.");
            int code = SettingsFile(import: true, changed);
            if (code != 0) return code;
            // What the restarted GearTray has saved.
            if (!FindSetting(Read(), full, out _, out _, out var now, out _)) { Console.WriteLine($"{full} isn't in {source} any more."); return 1; }
            Console.WriteLine($"{full} is {ShowSetting(now)} in {source} now.");
            // A choice may be typed in any case ("red" is kept as "Red").
            if (System.Text.Json.Nodes.JsonNode.DeepEquals(now, next) || ShowSetting(now).Equals(ShowSetting(next), StringComparison.OrdinalIgnoreCase)) return 0;
            Console.WriteLine("That isn't the value asked for; GearTray's log may say why.");
            return 1;
        }
        finally
        {
            try { File.Delete(changed); if (temp is not null) Directory.Delete(temp, recursive: true); } catch (Exception) { }
        }
    }

    private static string ShowSetting(System.Text.Json.Nodes.JsonNode? node) => node is null ? "null" : node.ToJsonString(ShowJson);

    /// <summary>Every setting as "Path = value"; a long list of plain values (the keyboard's colors) on one line, shortened.</summary>
    private static IEnumerable<(string Path, string Text)> SettingLeaves(System.Text.Json.Nodes.JsonNode? node, string path)
    {
        switch (node)
        {
            case System.Text.Json.Nodes.JsonObject o:
                foreach (var (name, child) in o)
                    foreach (var leaf in SettingLeaves(child, path.Length == 0 ? name : $"{path}.{name}")) yield return leaf;
                break;
            case System.Text.Json.Nodes.JsonArray a when a.Count == 0 || a.All(x => x is null or System.Text.Json.Nodes.JsonValue):
                string items = string.Join(", ", a.Take(6).Select(ShowSetting));
                yield return (path, a.Count <= 6 ? $"[{items}]" : $"[{items}, … {a.Count} in all]");
                break;
            case System.Text.Json.Nodes.JsonArray a:
                for (int i = 0; i < a.Count; i++)
                    foreach (var leaf in SettingLeaves(a[i], $"{path}.{i}")) yield return leaf;
                break;
            default:
                yield return (path, ShowSetting(node));
                break;
        }
    }

    /// <summary>A setting by its path (any case); the parent, the key in it, the node, and the path as settings.json spells it.</summary>
    private static bool FindSetting(System.Text.Json.Nodes.JsonNode root, string path, out System.Text.Json.Nodes.JsonNode parent,
        out string key, out System.Text.Json.Nodes.JsonNode? node, out string full)
    {
        parent = root; key = ""; node = root; full = "";
        var spelled = new List<string>();
        foreach (string part in path.Split('.'))
        {
            if (node is System.Text.Json.Nodes.JsonObject o
                && o.Select(p => p.Key).FirstOrDefault(k => k.Equals(part, StringComparison.OrdinalIgnoreCase)) is string match)
            {
                parent = o; key = match; node = o[match];
            }
            else if (node is System.Text.Json.Nodes.JsonArray a && int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int i) && i < a.Count)
            {
                parent = a; key = part; node = a[i];
            }
            else return false;
            spelled.Add(key);
        }
        full = string.Join(".", spelled);
        return spelled.Count > 0;
    }

    /// <summary>
    /// --status: the running GearTray writes status.json into its own folder (any program of yours may ask, and read it), then
    /// this shows it. json: the file as it is, for scripts and agents.
    /// </summary>
    private static int Status(bool json)
    {
        var requested = DateTime.Now;
        int answer = UI.DeviceChangeWindow.RequestStatus(out int pid);
        string? file = answer switch
        {
            UI.DeviceChangeWindow.StatusInDataFolder => Path.Combine(Elevation.DataDir, "status.json"),
            UI.DeviceChangeWindow.StatusInUserFolder => Path.Combine(Log.UserDirectory, "status.json"),
            _ => null,
        };
        if (file is null)
        {
            Console.WriteLine(answer switch
            {
                UI.DeviceChangeWindow.NotRunning => "GearTray isn't running.",
                UI.DeviceChangeWindow.NoAnswer => $"The running GearTray (process {pid}) didn't answer within 10 s.",
                UI.DeviceChangeWindow.FileProblem => $"The running GearTray (process {pid}) couldn't write status.json; its log says why.",
                UI.DeviceChangeWindow.Refused => $"Windows kept the request from the running GearTray (process {pid}): it has admin rights " +
                                                 "and is older than --status, which it lets through from any command line.",
                _ => $"The running GearTray (process {pid}) answered {answer}: an older version without --status?",
            });
            return 1;
        }
        string text = File.ReadAllText(file);
        var report = System.Text.Json.JsonSerializer.Deserialize<StatusReport>(text)
                     ?? throw new InvalidDataException("status.json is empty");
        if (report.Written < requested.AddSeconds(-2))
        {
            Console.WriteLine($"{file} is from {report.Written:HH:mm:ss}, not from this request.");
            return 1;
        }
        if (json)
        {
            // As GearTray wrote it, every field kept, but with "+" and "°" as they are rather than \u escapes.
            Console.WriteLine(System.Text.Json.Nodes.JsonNode.Parse(text)!.ToJsonString(new System.Text.Json.JsonSerializerOptions
                { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return 0;
        }

        Console.WriteLine($"GearTray {report.Version}, process {report.Process}, {(report.Admin ? "with" : "without")} admin rights, " +
                          $"running since {report.Started:yyyy-MM-dd HH:mm:ss}");
        Console.WriteLine($"Settings: {report.SettingsFile}");
        foreach (var d in report.Devices)
        {
            var parts = new List<string>();
            if (d.Connected)
            {
                // "ROG Harpe … (via Omni receiver)" after the name says "(via Omni receiver)".
                string detail = d.Detail ?? "";
                if (detail.StartsWith(d.Name, StringComparison.Ordinal)) detail = detail[d.Name.Length..].Trim();
                parts.Add(detail.Length == 0 ? "connected"
                    : detail.StartsWith('(') && detail.EndsWith(')') ? $"connected {detail}" : $"connected ({detail})");
            }
            else parts.Add("not connected");
            if (d.Problem is { Length: > 0 } problem) parts.Add(problem);
            if (d.BatteryPercent is int pct) parts.Add($"battery {pct}%{(d.Charging == true ? " charging" : "")}");
            if (d.Note is { Length: > 0 } note) parts.Add(note);
            Console.WriteLine($"  {d.Kind,-10}  {d.Name}: {string.Join(", ", parts)}");
        }
        Console.WriteLine($"CPU temperature: {(report.CpuTemperature is int t ? $"{t} °C" : $"not known ({report.CpuTemperatureStatus})")}");
        Console.WriteLine($"Game mode {(report.GameMode ? "on" : "off")}; game running: {report.Game ?? "none"}; program profile: {report.ProgramProfile ?? "none"}");
        if (report.Hdr is { } hdr) Console.WriteLine($"HDR: {hdr}");
        Console.WriteLine(report.PenDrivesCursor
            ? "Tablet driver: on (the pen moves the cursor whenever the tablet is connected)"
            : "Tablet driver: off (turned off on the Tablet tab, or Wacom's driver is installed)");
        return 0;
    }

    /// <summary>After installing: starts the installed GearTray through its logon task, the way a sign-in does, and waits until it answers.</summary>
    private static bool StartInstalled()
    {
        if (UI.DeviceChangeWindow.IsRunning()) { Console.WriteLine("GearTray is already running."); return true; }
        if (!Elevation.StartupTaskExists()) { Console.WriteLine("GearTray has no logon task (it isn't installed, or its start at sign-in is turned off)."); return false; }
        if (!Elevation.StartInstalled()) { Console.WriteLine(Elevation.NotStartedNote); return false; }
        for (int i = 0; i < 20; i++, Thread.Sleep(500))
        {
            int answer = UI.DeviceChangeWindow.RequestStatus(out int pid);
            if (answer == UI.DeviceChangeWindow.StatusInDataFolder) { Console.WriteLine($"It's running now, with admin rights (process {pid})."); return true; }
            if (answer == UI.DeviceChangeWindow.StatusInUserFolder) { Console.WriteLine($"GearTray runs (process {pid}), but without admin rights."); return false; }
        }
        Console.WriteLine($"GearTray started but doesn't answer. {Path.Combine(Elevation.DataDir, "log.txt")} may say why.");
        return false;
    }

    /// <summary>
    /// --export-settings / --import-settings: the running GearTray does what its Export and Import buttons do, so scripts
    /// and tests needn't operate its window. An import is checked here first (to say exactly what's wrong), then by
    /// GearTray, which restarts with it; this waits for the new GearTray and says so.
    /// </summary>
    private static int SettingsFile(bool import, string path)
    {
        string name = Path.GetFileName(path);
        if (import)
        {
            try
            {
                SettingsStore.Import<AppSettings>(path, out var fixes);
                foreach (var fix in fixes) Console.WriteLine($"In {name}, {fix}.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"{name} can't be read: {ex.Message}");
                return 1;
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
            {
                Console.WriteLine($"{name} isn't a GearTray settings file.");
                return 1;
            }
        }
        int answer = UI.DeviceChangeWindow.SendCommand(
            import ? UI.DeviceChangeWindow.CommandImportSettings : UI.DeviceChangeWindow.CommandExportSettings, path, out int pid);
        switch (answer)
        {
            case UI.DeviceChangeWindow.NotRunning when !import:
            {
                // Nothing running to ask: the saved settings as they are, the installed GearTray's if there are any.
                string installed = Path.Combine(Elevation.DataDir, "settings.json");
                string saved = File.Exists(installed) ? installed : SettingsStore.FilePath;
                if (!File.Exists(saved)) { Console.WriteLine("GearTray isn't running and has no saved settings."); return 1; }
                SettingsStore.Export(SettingsStore.Import<AppSettings>(saved), path);
                Console.WriteLine($"GearTray isn't running: its saved settings ({saved}) are copied to {path}.");
                return 0;
            }
            case UI.DeviceChangeWindow.NotRunning:
                Console.WriteLine("GearTray isn't running: start it, then import.");
                return 1;
            case UI.DeviceChangeWindow.Refused:
                Console.WriteLine("The running GearTray has admin rights, so it only takes this from a command line with admin rights (run it as administrator).");
                return 1;
            case UI.DeviceChangeWindow.NoAnswer:
                Console.WriteLine("The running GearTray didn't answer within 30 s.");
                return 1;
            case UI.DeviceChangeWindow.FileProblem:
                Console.WriteLine($"GearTray couldn't {(import ? "read" : "write")} {path}; its log says why.");
                return 1;
            case UI.DeviceChangeWindow.NotSettings:
                Console.WriteLine($"GearTray says {name} isn't a GearTray settings file.");
                return 1;
            case UI.DeviceChangeWindow.Done when !import:
                Console.WriteLine($"The running GearTray (process {pid}) exported its settings to {path}.");
                return 0;
            case UI.DeviceChangeWindow.Done:
                break;
            default:
                Console.WriteLine($"The running GearTray answered {answer}: an older version without this command?");
                return 1;
        }

        Console.WriteLine($"The running GearTray (process {pid}) took the settings in {name} and restarts with them.");
        try
        {
            using var old = System.Diagnostics.Process.GetProcessById(pid);
            if (!old.WaitForExit(30_000)) { Console.WriteLine("It hasn't exited after 30 s."); return 1; }
        }
        catch (ArgumentException) { } // gone already
        // Not just a new process: one that answers, so it has read the settings and takes the next command.
        for (int i = 0; i < 60; i++)
        {
            Thread.Sleep(500);
            if (UI.DeviceChangeWindow.RequestStatus(out int started) is UI.DeviceChangeWindow.StatusInDataFolder or UI.DeviceChangeWindow.StatusInUserFolder && started != pid)
            {
                Console.WriteLine($"GearTray runs again (process {started}) with the imported settings.");
                return 0;
            }
        }
        Console.WriteLine("It exited, but no new GearTray answered within 30 s.");
        return 1;
    }

    /// <summary>
    /// The pen moves the cursor for some seconds, as the tray would have it (the saved tablet settings, or the defaults),
    /// without the tray: for trying GearTray's driver while another GearTray runs. Everything held is let go at the end.
    /// </summary>
    private static int TabletDrive(DeviceManager mgr, int seconds)
    {
        ApplicationConfiguration.Initialize(); // per-monitor DPI aware, as the tray is: screens in real pixels
        var t = mgr.Get<WacomIntuos>();
        if (t is not { Connected: true })
        {
            Console.WriteLine("No Wacom Intuos connected" + (t?.Problem is { } p ? $": {p}" : " (by USB cable)"));
            return 1;
        }
        if (WacomIntuos.WacomDriverInstalled)
        {
            Console.WriteLine("Wacom's driver is installed: it drives the pen, so GearTray doesn't.");
            return 1;
        }
        // Read only: Load would make a backup copy or set an unreadable file aside, next to the installed GearTray's.
        var mapping = (SettingsStore.Peek<AppSettings>() ?? new AppSettings()).Tablet.ToMapping();

        // Without the pen: a move the way the pen makes one, to the pixel the cursor is on, is taken and leaves it there.
        var at = Cursor.Position;
        bool taken = Input.PenDriver.MoveCursor(at.X, at.Y, mapping.VirtualScreen);
        Thread.Sleep(50);
        var after = Cursor.Position;
        bool moves = taken && after == at;
        Console.WriteLine(moves
            ? $"ok   SendInput: a move to the cursor's own pixel ({at.X}, {at.Y}) was taken and left it there"
            : $"FAIL SendInput: taken {taken}, the cursor went from ({at.X}, {at.Y}) to ({after.X}, {after.Y})");

        // Runs on the reader thread after the driver's own handler (it subscribed first), so the move for this report
        // has been sent: the cursor is on this report's point, or still on the last one's if Windows hasn't moved it yet.
        int inRange = 0, onTarget = 0, tips = 0, lower = 0, upper = 0;
        PenSample last = default;
        (int X, int Y)? before = null;
        void Check(PenSample s)
        {
            if (s.Tip && !last.Tip) tips++;
            if (s.LowerButton && !last.LowerButton) lower++;
            if (s.UpperButton && !last.UpperButton) upper++;
            last = s;
            if (!s.InRange) { before = null; return; }
            var want = Input.PenDriver.ToScreen(mapping, t.MaxX, t.MaxY, s.X, s.Y);
            var now = Cursor.Position;
            inRange++;
            if ((now.X, now.Y) == want || (now.X, now.Y) == before) onTarget++;
            before = want;
        }
        using (var pen = new Input.PenDriver(t) { Mapping = mapping })
        {
            t.Pen += Check;
            Console.WriteLine($"For {seconds} s the pen moves the cursor: the tablet is {mapping.Target} " +
                              $"(desktop {mapping.VirtualScreen}), proportions {(mapping.KeepProportions ? "kept" : "stretched")}, " +
                              $"buttons {mapping.LowerButton} / {mapping.UpperButton}.");
            try { Thread.Sleep(TimeSpan.FromSeconds(seconds)); }
            finally { t.Pen -= Check; }
        }
        Console.WriteLine($"Done, the pen is left alone again. Cursor on the pen's point in {onTarget} of {inRange} reports " +
                          $"with the pen in range; {tips} touches, lower button {lower}×, upper button {upper}×.");
        return moves ? 0 : 1;
    }

    /// <summary>Offline checks: a pen report decoded, and tablet points mapped to screen pixels and SendInput coordinates.</summary>
    private static int TabletTest()
    {
        int failed = 0;
        void Check(string what, bool ok, string detail = "")
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(detail.Length > 0 ? ": " + detail : "")}");
            if (!ok) failed++;
        }

        // 0x10: in range + tip + upper button, X 15200 (0x003B60), Y 9500 (0x00251C), pressure 2048, distance 7.
        var report = new byte[192];
        report[0] = 0x10; report[1] = 0x20 | 0x01 | 0x04;
        report[2] = 0x60; report[3] = 0x3B; report[5] = 0x1C; report[6] = 0x25;
        report[8] = 0x00; report[9] = 0x08; report[16] = 7;
        var s = WacomIntuos.ParsePen(report);
        Check("pen report", s == new PenSample(true, true, false, true, 15200, 9500, 2048, 7), s.ToString());

        const int maxX = 15200, maxY = 9500;
        var screen = new Rectangle(0, 0, 2560, 1440);
        var desktop = new Rectangle(-1920, 0, 1920 + 2560, 1440);
        Input.PenMapping Map(Rectangle target, bool keep = false, bool left = false) =>
            new(target, desktop, keep, left, Input.PenButtonAction.RightClick, Input.PenButtonAction.MiddleClick);
        (int, int) At(Input.PenMapping m, int x, int y) => Input.PenDriver.ToScreen(m, maxX, maxY, x, y);

        Check("top left corner", At(Map(screen), 0, 0) == (0, 0), At(Map(screen), 0, 0).ToString());
        Check("bottom right corner", At(Map(screen), maxX, maxY) == (2559, 1439), At(Map(screen), maxX, maxY).ToString());
        Check("middle", At(Map(screen), maxX / 2, maxY / 2) == (1280, 720), At(Map(screen), maxX / 2, maxY / 2).ToString());
        Check("past the edge stays on the screen", At(Map(screen), maxX + 500, -300) == (2559, 0), At(Map(screen), maxX + 500, -300).ToString());
        var left = new Rectangle(-1920, 0, 1920, 1080);
        Check("screen left of the main one", At(Map(left), 0, 0) == (-1920, 0) && At(Map(left), maxX, maxY) == (-1, 1079),
            $"{At(Map(left), 0, 0)} {At(Map(left), maxX, maxY)}");
        // 16:9 screen on the 16:10 tablet: the full width, and 8550 of the 9500 points of height (475 left out above and below).
        var keep = Map(screen, keep: true);
        Check("proportions: band above unused", At(keep, 0, 475) == (0, 0) && At(keep, 0, 300) == (0, 0), $"{At(keep, 0, 475)} {At(keep, 0, 300)}");
        Check("proportions: band below unused", At(keep, maxX, 9025) == (2559, 1439), At(keep, maxX, 9025).ToString());
        Check("proportions: middle stays the middle", At(keep, maxX / 2, maxY / 2) == (1280, 720), At(keep, maxX / 2, maxY / 2).ToString());
        // An upright screen (1080 x 1920) is narrower than the tablet: the middle part of its width is used.
        var upright = Map(new Rectangle(0, 0, 1080, 1920), keep: true);
        int used = (int)Math.Round(maxY * 1080.0 / 1920);
        Check("proportions, upright screen: sides unused", At(upright, (maxX - used) / 2, 0) == (0, 0) && At(upright, (maxX + used) / 2 + 1, maxY) == (1079, 1919),
            $"{At(upright, (maxX - used) / 2, 0)} {At(upright, (maxX + used) / 2 + 1, maxY)}");
        Check("left-handed: turned around", At(Map(screen, left: true), 0, 0) == (2559, 1439) && At(Map(screen, left: true), maxX, maxY) == (0, 0),
            $"{At(Map(screen, left: true), 0, 0)} {At(Map(screen, left: true), maxX, maxY)}");

        // SendInput's absolute coordinates: Windows turns them back into pixel = n * width / 65536, rounded down.
        bool roundTrip = true;
        foreach (int width in new[] { 1, 640, 1920, 2560, 4480, 7680, 11520 })
            for (int p = 0; p < width; p += Math.Max(1, width / 97))
            {
                int n = Input.PenDriver.Normalize(p - 1920, -1920, width);
                if (n is < 0 or > 65535 || (int)((long)n * width / 65536) != p) { roundTrip = false; Console.WriteLine($"   width {width} pixel {p} -> {n}"); }
            }
        int lastPixel = Input.PenDriver.Normalize(4479 - 1920, -1920, 4480);
        Check("SendInput coordinates land on the pixel meant", roundTrip && (int)((long)lastPixel * 4480 / 65536) == 4479);

        Console.WriteLine(failed == 0 ? "All tablet checks passed." : $"{failed} tablet check(s) failed.");
        return failed == 0 ? 0 : 1;
    }

    private static RazerHuntsmanElite Keyboard(DeviceManager m) =>
        m.Get<RazerHuntsmanElite>() is { Connected: true } k ? k : throw new InvalidOperationException("Keyboard not available: " + m.Get<RazerHuntsmanElite>()?.Problem);

    private static RogOmniMouse Mouse(DeviceManager m) =>
        m.Get<RogOmniMouse>() is { Connected: true } mm ? mm : throw new InvalidOperationException("Mouse not connected");

    private static int Probe(DeviceManager mgr)
    {
        Console.WriteLine($"Elevated: {Elevation.IsAdmin}");
        Console.WriteLine($"Log file: {Log.FilePath}  (APPDATA env: {Environment.GetEnvironmentVariable("APPDATA")}, cwd: {Environment.CurrentDirectory})");
        foreach (var dev in mgr.Devices)
        {
            Console.WriteLine();
            Console.WriteLine($"== {dev.Name} [{dev.Kind}] ==");
            Console.WriteLine($"   connected: {dev.Connected}   {dev.Detail}   {(dev.Problem is null ? "" : "problem: " + dev.Problem)}");
            if (!dev.Connected) continue;
            mgr.Run(() =>
            {
                if (dev is IHasBattery b) Section("battery", () => Fmt(b.ReadBattery()));
                switch (dev)
                {
                    case RogOmniMouse m:
                        Section("paired IDs", () => string.Join(", ", m.PairedPids.Select(p => p.ToString("X4"))));
                        Section("booster", () => m.Booster.ToString());
                        Section("lighting", () => string.Join("; ", m.ReadLighting()));
                        Section("settings", () =>
                        {
                            var s = m.ReadSettings();
                            return $"profile(raw) {s.ProfileRaw}, active DPI stage {s.ActiveStage}, DPI {string.Join("/", s.Dpi)}, " +
                                   $"stage colors {string.Join(" ", s.DpiColors.Select(c => $"#{c.R:X2}{c.G:X2}{c.B:X2}"))}, polling {s.PollingHz} Hz, " +
                                   $"button response {s.DebounceMs} ms, angle snapping {s.AngleSnapping}, lift-off {(s.LiftOffHigh ? "high" : "low")}, " +
                                   $"sleep {(s.SleepMinutes == 0 ? "never" : s.SleepMinutes + " min")}, low-battery warning {s.LowBatteryWarning}%";
                        });
                        break;
                    case WacomIntuos t:
                        Section("tablet", () => $"{t.Model}, active area {t.AreaText} ({t.MaxX} x {t.MaxY}), data mode {t.DataMode?.ToString() ?? "unknown"}, " +
                                                $"Wacom's driver {(WacomIntuos.WacomDriverInstalled ? "installed" : "not installed")}");
                        break;
                    case RazerHuntsmanElite k:
                        Section("brightness", () => k.GetBrightness() + "%");
                        Section("game mode", () => k.GetGameMode() ? "on" : "off");
                        break;
                    case ArctisNovaProWireless h:
                        Section("state", () =>
                        {
                            var s = h.ReadState();
                            return $"headset {(s.HeadsetOnline ? "on" : "off")}, battery {s.BatteryPercent?.ToString() ?? "?"}%{(s.Charging ? " (charging)" : "")}, " +
                                   $"spare battery {s.SpareBatteryPercent?.ToString() ?? "?"}%, noise {s.Noise}, transparency {s.TransparencyLevel}, " +
                                   $"mic {(s.MicMuted ? "muted" : "live")} vol {s.MicVolume}, mic LED {s.MicLedBrightness}, sidetone {s.Sidetone}, " +
                                   $"EQ {s.EqPreset} [{string.Join(" ", s.EqBandsDb)}], ChatMix {s.ChatMixGame}/{s.ChatMixChat}, " +
                                   $"auto-off idx {s.AutoOffIndex}, OLED {s.OledBrightness}, " +
                                   $"screen dims after {(ArctisNovaProWireless.DimMinutes[Math.Clamp(s.DimTimerIndex, 0, 6)] is int dm and > 0 ? dm + " min" : "never")}, " +
                                   $"home screen {(s.HomeScreenSimple ? "simple" : "detailed")}";
                        });
                        break;
                }
                return 0;
            });
        }
        return 0;
    }

    private static void Section(string label, Func<string> read)
    {
        try { Console.WriteLine($"   {label}: {read()}"); }
        catch (Exception ex) { Console.WriteLine($"   {label}: ERROR {ex.GetType().Name}: {ex.Message}"); }
    }

    private static string Fmt(BatteryInfo? b) => b is null ? "unknown" : $"{b.Percent}%{(b.Charging ? " charging" : "")}";

    private static Color ParseColor(string s) =>
        Color.FromArgb(int.Parse(s.TrimStart('#'), NumberStyles.HexNumber) | unchecked((int)0xFF000000));

    private static int MouseLight(DeviceManager mgr, List<string> a)
    {
        bool save = a.Remove("--save");
        var mode = Enum.Parse<MouseLightMode>(a[1], ignoreCase: true);
        var color = a.Count > 2 ? ParseColor(a[2]) : Color.White;
        int brightness = a.Count > 3 ? int.Parse(a[3]) : 100;
        return mgr.Run(() =>
        {
            Mouse(mgr).ApplyLighting(new MouseLighting(mode, color, brightness), save);
            Console.WriteLine($"Mouse lighting: {Mouse(mgr).ReadLighting()[0]}{(save ? " (saved)" : "")}");
            return 0;
        });
    }

    private static int KbLight(DeviceManager mgr, List<string> a)
    {
        bool save = a.Remove("--save");
        string name = a[1].ToLowerInvariant();
        var effect = name == "wave-reverse" ? KeyboardEffect.Wave : Enum.Parse<KeyboardEffect>(name, ignoreCase: true);
        var color = a.Count > 2 ? ParseColor(a[2]) : Color.White;
        int brightness = a.Count > 3 ? int.Parse(a[3]) : 100;
        if (new KeyboardLighting(effect, color, brightness).IsSoftware)
        {
            Console.WriteLine($"{name} is drawn by GearTray itself, not by the keyboard: choose it on the Keyboard tab, or try it with --kb-effect-test {name} SECONDS.");
            return 1;
        }
        return mgr.Run(() =>
        {
            Keyboard(mgr).Apply(new KeyboardLighting(effect, color, brightness, name == "wave-reverse"), save);
            Console.WriteLine($"Keyboard lighting: {name} #{color.R:X2}{color.G:X2}{color.B:X2} {brightness}%{(save ? " (saved)" : "")}");
            return 0;
        });
    }

    private static readonly Effects.DashboardData SampleDashboard = new("ELDEN RING", DateTime.Now.AddMinutes(-83), MouseBattery: new(64, false));

    /// <summary>
    /// Render every base-station page to PNGs (4× size) without touching the device: FILE is the home page, and
    /// FILE-home / -media / -stats / -popup.png the others, with sample data.
    /// </summary>
    private static int ScreenPreview(string file)
    {
        var now = new DateTime(2026, 11, 7, 21, 47, 12); // fixed, so the pictures only change when the drawing does
        var media = new MediaInfo("Everlong (Acoustic Version)", "Foo Fighters", "Spotify", true, TimeSpan.FromSeconds(83), TimeSpan.FromSeconds(231), TimeSpan.FromSeconds(83));
        var noTimeline = media with { Title = "Alysa Liu wins the Olympic gold medal", Artist = "Team USA", App = "Firefox", Duration = TimeSpan.Zero, PlayingFor = TimeSpan.FromSeconds(42) };
        var stats = new PcStatsInfo(23, 18.4, 63.6, 97, 64, 9.1, 16, CpuTemp: 61, Fps: 143, FpsLow: 98, FpsAvg: 141);
        string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, Path.GetFileNameWithoutExtension(file));
        // A server, a weather place, and both batteries known.
        var home = new Effects.HomeData(true, 38, 12.3, 0.4, Effects.ServerState.On, WeatherSet: true, Weather: new(7.4, 2, true),
            HeadsetBattery: new(88, false), MouseBattery: new(64, false));
        var homeTime = now;
        // The widest of everything: 23:58:58 on "Wed 30 May" (drawn a pixel right and down by the burn-in shift),
        // "Server: Off", 118 MB/s, and 100 for the volume and both batteries with 12 °C rain.
        var lateTime = new DateTime(2029, 5, 30, 23, 58, 58);
        var widest = home with
        {
            Server = Effects.ServerState.Off, Volume = 100, DownMBps = 118, UpMBps = 9.9,
            HeadsetBattery = new(100, false), MouseBattery = new(100, false), Weather = new(12.2, 63, true),
        };
        // No server: the longest full date ("Wednesday 30 September" doesn't fit, so the month is shortened).
        var longDate = new DateTime(2026, 9, 30, 23, 58, 58);
        var bare = home with { Server = Effects.ServerState.NotSet, HeadsetOn = false };
        SavePreview(Effects.BaseStationScreen.RenderHome(home, homeTime), file);
        SavePreview(Effects.BaseStationScreen.RenderHome(widest, lateTime), stem + "-home-widest.png");
        var wave = SampleWave();
        SavePreview(Effects.BaseStationScreen.RenderMedia(media, wave, now), stem + "-media.png");
        SavePreview(Effects.BaseStationScreen.RenderMedia(noTimeline, wave, now), stem + "-media-no-timeline.png");
        SaveGrid(
        [
            ("Now playing", Effects.BaseStationScreen.RenderMedia(media, wave, now)),
            ("Firefox, position not known yet", Effects.BaseStationScreen.RenderMedia(noTimeline, wave, now)),
            ("A quiet moment (silence is a dotted line)", Effects.BaseStationScreen.RenderMedia(media, wave.Select((p, i) => i < 40 ? p : 0f).ToArray(), now)),
            ("First seconds (the wave fills in from the right)", Effects.BaseStationScreen.RenderMedia(media, wave[^12..], now)),
            ("A long artist name", Effects.BaseStationScreen.RenderMedia(media with { Artist = "Florence + The Machine & Kendrick Lamar" }, wave, now)),
            ("No artist (some players)", Effects.BaseStationScreen.RenderMedia(noTimeline with { Artist = "" }, wave, now)),
        ], stem + "-media-grid.png");
        SaveGrid(
        [
            ("Home", Effects.BaseStationScreen.RenderHome(home, homeTime)),
            ("Widest values", Effects.BaseStationScreen.RenderHome(widest, lateTime)),
            ("No server, headset off", Effects.BaseStationScreen.RenderHome(bare, longDate)),
            ("First second (no answers yet)", Effects.BaseStationScreen.RenderHome(home with { Server = Effects.ServerState.Checking, Weather = null, HeadsetBattery = null }, homeTime)),
        ], stem + "-home.png");
        SaveGrid(
        [
            ("PC stats", Effects.BaseStationScreen.RenderStats(Played83(1), stats, PreviewTime(1))),
            ("No average yet (first seconds, or frames can't be counted)", Effects.BaseStationScreen.RenderStats(Played83(1), stats with { FpsAvg = null }, PreviewTime(1))),
        ], stem + "-stats.png");
        SavePreview(Effects.BaseStationScreen.RenderPopup("Game mode", "On", now), stem + "-popup.png");

        // The bottom row (volume, headset battery, mouse battery, weather) in its other states.
        SaveGrid(
        [
            ("Mouse charging, 41", Effects.BaseStationScreen.RenderHome(home with { MouseBattery = new(41, true) }, homeTime)),
            ("Headset charging, 50", Effects.BaseStationScreen.RenderHome(home with { HeadsetBattery = new(50, true) }, homeTime)),
            ("Headset off, clear night, 4 °C", Effects.BaseStationScreen.RenderHome(home with { HeadsetOn = false, Weather = new(3.6, 0, false) }, homeTime)),
            ("No mouse (or not read yet)", Effects.BaseStationScreen.RenderHome(home with { MouseBattery = null }, homeTime)),
            ("No weather place set", Effects.BaseStationScreen.RenderHome(home with { WeatherSet = false, Weather = null }, homeTime)),
            ("Extreme: three 100s, charging, snow at -28 °C", Effects.BaseStationScreen.RenderHome(widest with { MouseBattery = new(100, true), Weather = new(-27.6, 73, true) }, lateTime)),
        ], stem + "-home-bottom.png");
        // 0.16.0: the mouse asleep. Before, it kept its last reading, bolt and all, forever (that page can't be drawn any
        // more: the drawing is today's). Now: no bolt, and a dash after an hour.
        SaveGrid(
        [
            ("Now: mouse awake and charging", Effects.BaseStationScreen.RenderHome(home with { MouseBattery = new(41, true) }, homeTime)),
            ("Now: mouse asleep (last level, no bolt)", Effects.BaseStationScreen.RenderHome(home with { MouseBattery = new(41, false) }, homeTime)),
            ("Now: asleep for over an hour (dash)", Effects.BaseStationScreen.RenderHome(home with { MouseBattery = new(41, false), MouseStale = true }, homeTime)),
        ], stem + "-mouse-asleep.png");
        // 0.19.2: the spare battery's level while the headset is off.
        var off = home with { HeadsetOn = false, SpareBattery = 25 };
        SaveGrid(
        [
            ("Headset off, spare at 25", Effects.BaseStationScreen.RenderHome(off, homeTime)),
            ("Headset on (no spare shown)", Effects.BaseStationScreen.RenderHome(home with { SpareBattery = 25 }, homeTime)),
            ("Widest: 100s, -28 °C", Effects.BaseStationScreen.RenderHome(widest with { HeadsetOn = false, SpareBattery = 100, MouseBattery = new(100, true), Weather = new(-27.6, 73, true) }, lateTime)),
            ("Spare not known (as before)", Effects.BaseStationScreen.RenderHome(off with { SpareBattery = null }, homeTime)),
        ], stem + "-home-spare.png");
        using (var icons = Effects.BaseStationScreen.WeatherIconSheet()) icons.Save(stem + "-weather-icons.png");
        return 0;
    }

    /// <summary>
    /// 13 s of made-up sound-meter peaks for the now-playing wave (one per 200 ms tick), in the range the real meter
    /// gave for a video: about 0.03 to 0.35.
    /// </summary>
    private static float[] SampleWave()
    {
        var r = new Random(7);
        return Enumerable.Range(0, 64)
            .Select(i => (float)Math.Clamp(0.06 + 0.26 * Math.Abs(Math.Sin(i * 0.45)) * (0.7 + 0.3 * Math.Sin(i * 0.11)) + (r.NextDouble() - 0.5) * 0.08, 0.02, 0.35))
            .ToArray();
    }

    /// <summary>Several screen pages side by side (4× size, two per row), each with a caption, in one PNG.</summary>
    private static void SaveGrid(List<(string Caption, bool[] Pixels)> tiles, string file)
    {
        const int s = 4, gap = 24, caption = 34;
        int tw = ArctisNovaProWireless.ScreenWidth * s, th = ArctisNovaProWireless.ScreenHeight * s;
        int rows = (tiles.Count + 1) / 2;
        using var bmp = new Bitmap(2 * tw + 3 * gap, rows * (th + caption + gap) + gap);
        using (var g = Graphics.FromImage(bmp))
        using (var font = new Font("Segoe UI Semibold", 18f, GraphicsUnit.Pixel))
        {
            g.Clear(Color.FromArgb(45, 45, 48));
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            for (int i = 0; i < tiles.Count; i++)
            {
                int x0 = gap + (i % 2) * (tw + gap), y0 = gap + (i / 2) * (th + caption + gap);
                g.DrawString(tiles[i].Caption, font, Brushes.White, x0, y0);
                g.FillRectangle(new SolidBrush(Color.FromArgb(10, 10, 10)), x0, y0 + caption, tw, th);
                var px = tiles[i].Pixels;
                for (int y = 0; y < ArctisNovaProWireless.ScreenHeight; y++)
                    for (int x = 0; x < ArctisNovaProWireless.ScreenWidth; x++)
                        if (px[x + y * ArctisNovaProWireless.ScreenWidth]) g.FillRectangle(Brushes.White, x0 + x * s, y0 + caption + y * s, s - 1, s - 1);
            }
        }
        bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine($"Saved {file}");
    }

    private static DateTime PreviewTime(int second) => new(2026, 11, 7, 20, 0, second);
    private static Effects.DashboardData Played83(int second) => SampleDashboard with { GameStarted = PreviewTime(second).AddMinutes(-83) };

    private static void SavePreview(bool[] px, string file)
    {
        const int s = 4;
        using var bmp = new Bitmap(ArctisNovaProWireless.ScreenWidth * s, ArctisNovaProWireless.ScreenHeight * s);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(20, 20, 20));
            for (int y = 0; y < ArctisNovaProWireless.ScreenHeight; y++)
                for (int x = 0; x < ArctisNovaProWireless.ScreenWidth; x++)
                    if (px[x + y * ArctisNovaProWireless.ScreenWidth]) g.FillRectangle(Brushes.White, x * s, y * s, s - 1, s - 1);
        }
        bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine($"Saved {file}");
    }

    /// <summary>
    /// Run GearTray's real base-station screen for N seconds with sample batteries and a sample game (so the PC stats
    /// page takes part) plus whatever is really playing, then hand the screen back.
    /// </summary>
    private static int ScreenTest(DeviceManager mgr, int seconds)
    {
        var h = mgr.Get<ArctisNovaProWireless>() is { Connected: true } hh ? hh : throw new InvalidOperationException("Base station not connected");
        if (!h.CanDrawScreen) throw new NotSupportedException("No screen channel");
        using var sampler = new PcSampler(() => null, game => new SamplerNeeds(Stats: true, Fps: false));
        using var screen = new Effects.BaseStationScreen(mgr, () => SampleDashboard, sampler);
        screen.Start();
        Thread.Sleep(TimeSpan.FromSeconds(Math.Max(3, seconds) / 2.0));
        screen.Popup("Game mode", "On");
        Thread.Sleep(TimeSpan.FromSeconds(Math.Max(3, seconds) / 2.0));
        screen.Stop();
        mgr.RunAsync(() => { }).Wait(2000); // let the restore go out
        Console.WriteLine("Base station screen test done; normal screen restored.");
        return 0;
    }

    /// <summary>The CPU temperature through PawnIO, three readings a second apart (admin).</summary>
    private static int CpuTempTest()
    {
        for (int i = 0; i < 3; i++)
        {
            if (i > 0) Thread.Sleep(1000);
            var raw = CpuTemperature.ReadRaw();
            Console.WriteLine(raw is uint r
                ? $"CPU (Tctl): {CpuTemperature.Decode(r):0.0} °C   (THM_TCON_CUR_TMP 0x{r:X8})"
                : $"CPU temperature unavailable: {CpuTemperature.Status}");
        }
        return CpuTemperature.Status == "ready" ? 0 : 1;
    }

    /// <summary>
    /// Present calls per second of every process over N seconds, from the same events the FPS counter uses (admin).
    /// With "kernel", also every DxgKrnl present-keyword event per second, by process and event ID.
    /// </summary>
    private static int FpsTest(int seconds, bool kernel)
    {
        FpsCounter.UseTestSession(); // a trace of its own: the running GearTray's FPS counter keeps going
        Console.WriteLine($"Counting DXGI / Direct3D 9{(kernel ? " and DxgKrnl" : "")} presents for {seconds} s…");
        var (rates, byId, callbacks) = FpsCounter.Survey(seconds, kernel);
        if (rates.Count == 0)
        {
            Console.WriteLine(Elevation.IsAdmin ? "No DirectX presents seen: the trace didn't start (see above), or nothing draws with DirectX." : "Counting frames needs admin rights: nothing was counted.");
            if (!kernel || byId.Count == 0) return 1;
        }
        foreach (var (pid, perSecond) in rates.Take(10))
            Console.WriteLine($"   {perSecond,7:0.0}/s  {ProcessName(pid)} ({pid})");
        if (kernel)
        {
            Console.WriteLine($"DxgKrnl present-keyword events ({callbacks:0} a second in all), by process and event ID:");
            foreach (var (pid, id, perSecond) in byId.Take(40))
                Console.WriteLine($"   {perSecond,7:0.0}/s  id {id,4}  {ProcessName(pid)} ({pid})");
        }
        return 0;
    }

    private static string ProcessName(uint pid)
    {
        try { return System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; }
        catch (ArgumentException) { return "(exited)"; }
    }

    /// <summary>
    /// The FPS counter as GearTray runs it, on one process for N seconds (admin): every second Watch, Read, whether
    /// DxgKrnl is on and how many of its events arrived; then this process's CPU time.
    /// </summary>
    private static int FpsWatch(uint pid, int seconds)
    {
        if (!Elevation.IsAdmin) { Console.WriteLine("Counting frames needs admin rights."); return 1; }
        FpsCounter.UseTestSession(); // a trace of its own: the running GearTray's FPS counter keeps going
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        var cpuStart = me.TotalProcessorTime;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long kernelBefore = FpsCounter.KernelEvents;
        for (int i = 0; i < seconds; i++)
        {
            FpsCounter.Watch(pid);
            var (fps, low, avg) = FpsCounter.Read();
            long k = FpsCounter.KernelEvents;
            Console.WriteLine($"{i + 1,3} s  fps {fps?.ToString() ?? "–",4}  1% low {low?.ToString() ?? "–",4}  avg {avg?.ToString() ?? "–",4}  DxgKrnl {(FpsCounter.KernelOn ? "on " : "off")} ({k - kernelBefore} events)");
            kernelBefore = k;
            Thread.Sleep(1000);
        }
        var frames = FpsCounter.SessionFrames();
        FpsCounter.Stop();
        me.Refresh();
        double cpuMs = (me.TotalProcessorTime - cpuStart).TotalMilliseconds;
        Console.WriteLine($"Session: {frames?.Frames.ToString() ?? "–"} frames, 1% low {frames?.Low.ToString() ?? "–"}, {frames?.Hitches.ToString() ?? "–"} hitches");
        Console.WriteLine($"CPU: {cpuMs:0} ms in {clock.Elapsed.TotalSeconds:0} s = {cpuMs / clock.Elapsed.TotalMilliseconds * 100 / Environment.ProcessorCount:0.000}% of the whole CPU ({cpuMs / clock.Elapsed.TotalSeconds:0.00} ms a second)");
        return frames is null ? 1 : 0; // not even 100 frames: nothing was counted
    }

    /// <summary>How long one picture takes to reach the base station: 25 home pages as fast as possible, then its own screen.</summary>
    private static int ScreenSpeed(DeviceManager mgr)
    {
        var h = mgr.Get<ArctisNovaProWireless>() is { Connected: true, CanDrawScreen: true } hh ? hh : throw new InvalidOperationException("Base station screen not available");
        var full = new List<double>();
        var half = new List<double>();
        var clock = new System.Diagnostics.Stopwatch();
        for (int i = 0; i < 30; i++)
        {
            var frame = Effects.BaseStationScreen.RenderHome(new Effects.HomeData(true, 40, 1.0, 0.1), DateTime.Now);
            bool both = i < 12; // the first pictures whole, then only the right half
            mgr.Run(() => { clock.Restart(); h.DrawScreen(frame, left: both, right: true); clock.Stop(); return 0; });
            (both ? full : half).Add(clock.Elapsed.TotalMilliseconds);
        }
        mgr.Run(() => { h.RestoreScreen(); return 0; });
        var live = mgr.Run(() => h.ReadLive());
        Console.WriteLine($"Headset connected: {live.Online}, volume {live.Volume?.ToString() ?? "?"}%, battery {Fmt(live.Battery)}");
        Console.WriteLine($"Whole screen: average {full.Average():0.0} ms (fastest {full.Min():0.0}, slowest {full.Max():0.0})");
        Console.WriteLine($"Right half only: average {half.Average():0.0} ms (fastest {half.Min():0.0}, slowest {half.Max():0.0})");
        Console.WriteLine($"Sound meter at 5 updates a second: {half.Average() * 5 / 10:0.0}% of the device thread's time.");
        return 0;
    }

    /// <summary>What the screen's pages would show: the media session and PC stats, read N times a second apart.</summary>
    private static int ScreenData(int count)
    {
        PcStats.Read();
        for (int i = 0; i < Math.Max(1, count); i++)
        {
            Thread.Sleep(1000);
            var m = MediaSession.Read();
            Console.WriteLine(m is null ? "Now playing: no media session" : $"Now playing: {m}");
            if (m is not null) Console.WriteLine($"   timeline: {MediaSession.LastTimeline}");
        }
        Console.WriteLine($"PC stats: {PcStats.Read()}");
        return 0;
    }

    /// <summary>Re-bind the wheel click to Back, read it back, then put back what it did before and read again.</summary>
    private static int MouseButtonTest(DeviceManager mgr)
    {
        var m = Mouse(mgr);
        return mgr.Run(() =>
        {
            var before = m.ReadButtons();
            Console.WriteLine("Before:  " + string.Join(", ", before.Select(a => a.Name)));
            var original = before[2]; // the wheel click as the user set it up, not necessarily middle click
            var back = MouseAction.All.First(a => a.Name == "Back");
            bool changed = false, restored = false;
            try
            {
                m.WriteButtons(new Dictionary<int, MouseAction> { [2] = back });
                var now = m.ReadButtons();
                changed = now[2] == back;
                Console.WriteLine("Changed: " + string.Join(", ", now.Select(a => a.Name)));
            }
            finally
            {
                // Also when the change or the read failed halfway: the mouse must not be left with Back on the wheel.
                m.WriteButtons(new Dictionary<int, MouseAction> { [2] = original });
                var now = m.ReadButtons();
                restored = now.SequenceEqual(before);
                Console.WriteLine("Restored:" + string.Join(", ", now.Select(a => a.Name)));
            }
            Console.WriteLine($"{(changed ? "PASS" : "FAIL")}: the wheel click was changed");
            Console.WriteLine($"{(restored ? "PASS" : "FAIL")}: every button is as it was before");
            return changed && restored ? 0 : 1;
        });
    }

    /// <summary>Light W, A, S, D green, the arrow keys blue, Esc red, the underglow's left half yellow — to check the key map.</summary>
    private static int KeysTest(DeviceManager mgr, int seconds)
    {
        var kb = Keyboard(mgr);
        const int cols = RazerHuntsmanElite.MatrixCols;
        var frame = new byte[RazerHuntsmanElite.MatrixRows * cols * 3];
        void Set(int row, int col, Color c) { int o = (row * cols + col) * 3; frame[o] = c.R; frame[o + 1] = c.G; frame[o + 2] = c.B; }
        foreach (int sc in new[] { 0x11, 0x1E, 0x1F, 0x20 }) // W A S D
            if (HuntsmanLayout.Locate(0, sc, false, kb.IsIso) is var (r, c)) Set(r, c, Color.Lime);
        foreach (int sc in new[] { 0x48, 0x4B, 0x50, 0x4D }) // arrows
            if (HuntsmanLayout.Locate(0, sc, true, kb.IsIso) is var (r, c)) Set(r, c, Color.Blue);
        Set(0, 1, Color.Red);
        foreach (var cell in HuntsmanLayout.Cells.Where(x => x.IsUnderglow && x.Col < 10)) Set(cell.Row, cell.Col, Color.Yellow);
        Console.WriteLine($"Keyboard layout: {HuntsmanLayout.LayoutName(kb.Layout)} ({(kb.IsIso ? "ISO" : "ANSI")}), firmware ripple: {kb.HardwareRipple}");
        try
        {
            mgr.Run(() => { kb.SendFrame(frame); return 0; });
            Console.WriteLine("Showing: W A S D green, arrows blue, Esc red, left part of the underglow yellow.");
            Thread.Sleep(seconds * 1000);
        }
        finally { mgr.Run(() => { RestoreKeyboardLook(kb, store: false); return 0; }); } // the test frame would stay otherwise
        return 0;
    }

    /// <summary>Screen sampler check (no device needed): which method, how fast, what color.</summary>
    private static int SampleTest()
    {
        // 1) A changing picture: a square flashing red/blue in the middle of the main screen.
        var main = Screen.PrimaryScreen!;
        using (var flash = new Form
        {
            FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, TopMost = true, ShowInTaskbar = false,
            Bounds = new Rectangle(main.Bounds.X + main.Bounds.Width / 4, main.Bounds.Y + main.Bounds.Height / 4, main.Bounds.Width / 2, main.Bounds.Height / 2),
            BackColor = Color.Red,
        })
        using (var sampler = Effects.ScreenSamplers.Create(main))
        using (var gdi = new Effects.GdiSampler(main))
        {
            flash.Show();
            var grid = new byte[22 * 6 * 3];
            var gdiGrid = new byte[22 * 6 * 3];
            int c = (2 * 22 + 11) * 3; // a cell in the middle of the screen
            for (int i = 0; i < 6; i++)
            {
                flash.BackColor = i % 2 == 0 ? Color.Red : Color.Blue;
                flash.Refresh();
                // Keep the window responsive while the compositor picks the change up.
                bool ok = false;
                for (int k = 0; k < 10; k++) { Application.DoEvents(); ok = sampler.Sample(grid, 22, 6); }
                gdi.Sample(gdiGrid, 22, 6);
                string counters = sampler is Effects.DesktopDuplicationSampler d ? $" (frames {d.FramesAcquired}, with picture {d.PictureFrames})" : "";
                Console.WriteLine($"flash {(i % 2 == 0 ? "red " : "blue")}: {sampler.Method} ok={ok} center #{grid[c]:X2}{grid[c + 1]:X2}{grid[c + 2]:X2}{counters} | GDI center #{gdiGrid[c]:X2}{gdiGrid[c + 1]:X2}{gdiGrid[c + 2]:X2}");
            }
        }
        // 2) Speed on the real screen.
        bool allWork = true;
        foreach (var (screen, gdi) in Screen.AllScreens.SelectMany(s => new[] { (s, false), (s, true) }))
        {
            using Effects.IScreenSampler sampler = gdi ? new Effects.GdiSampler(screen) : Effects.ScreenSamplers.Create(screen);
            var grid = new byte[22 * 6 * 3];
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int ok = 0;
            for (int i = 0; i < 40; i++) if (sampler.Sample(grid, 22, 6)) ok++;
            double ms = sw.Elapsed.TotalMilliseconds / 40;
            long r = 0, g = 0, b = 0;
            for (int i = 0; i < grid.Length; i += 3) { r += grid[i]; g += grid[i + 1]; b += grid[i + 2]; }
            int n = grid.Length / 3;
            Console.WriteLine($"{screen.DeviceName} {screen.Bounds.Width}x{screen.Bounds.Height}: {sampler.Method}, {ok}/40 frames, " +
                              $"{ms:0.0} ms per call (includes waiting for screen changes), average color #{r / n:X2}{g / n:X2}{b / n:X2}");
            allWork &= ok > 0;
        }
        if (!allWork) Console.WriteLine("FAIL: a sampler gave no picture at all");
        return allWork ? 0 : 1;
    }

    private static int AudioTest()
    {
        using var meter = new Effects.AudioMeter();
        for (int i = 0; i < 10; i++)
        {
            var (l, r) = meter.Read();
            Console.WriteLine($"peak L {l:0.000}  R {r:0.000}");
            if (l is < 0 or > 1 || r is < 0 or > 1) { Console.WriteLine("FAIL: a peak is a number from 0 to 1"); return 1; }
            Thread.Sleep(200);
        }
        const int noDevice = unchecked((int)0x80070490); // "element not found": no playback device at all
        if (meter.Problem is { } p && p.HResult == noDevice) { Console.WriteLine("Skipped: this PC has no playback device now"); return 0; }
        if (meter.Problem is { } problem) { Console.WriteLine($"FAIL: the meter can't be read: {problem.Message}"); return 1; }
        Console.WriteLine("PASS: the default playback device's meter was read");
        return 0;
    }

    /// <summary>
    /// Offline: the picture of a turned screen, laid out as Windows hands it over, comes out the way it's shown. screens:
    /// also this PC's own screens, their picture from the graphics card against a plain screen copy (nothing is shown).
    /// </summary>
    private static int AmbientTest(bool screens)
    {
        bool ok = true;
        const int cols = 22, rows = 6;
        foreach (var screen in screens ? Screen.AllScreens : [])
        {
            string name = $"{screen.DeviceName.TrimStart('\\', '.')} {screen.Bounds.Width}x{screen.Bounds.Height}";
            if (Effects.ScreenSamplers.TryGpu(screen) is not Effects.DesktopDuplicationSampler gpu) { Console.WriteLine($"{name}: no picture from the graphics card now"); continue; }
            using var gdi = new Effects.GdiSampler(screen);
            byte[] card = new byte[cols * rows * 3], copy = new byte[cols * rows * 3], turned = new byte[cols * rows * 3];
            using (gpu) for (int i = 0; i < 50 && gpu.PictureFrames == 0; i++) gpu.Sample(card, cols, rows);
            gdi.Sample(copy, cols, rows);
            if (gpu.PictureFrames == 0) { Console.WriteLine($"{name}: its picture didn't change, so the graphics card gave none to compare"); continue; }
            double Apart(byte[] a, byte[] b) => a.Zip(b, (x, y) => (double)Math.Abs(x - y)).Average();
            for (int y = 0; y < rows; y++) for (int x = 0; x < cols; x++) for (int c = 0; c < 3; c++) turned[(y * cols + x) * 3 + c] = copy[((rows - 1 - y) * cols + cols - 1 - x) * 3 + c];
            double same = Apart(card, copy), upsideDown = Apart(card, turned);
            bool right = same < 12 && same <= upsideDown;
            Console.WriteLine($"{(right ? "PASS" : "FAIL")}: {name}: {same:0.0} of 255 apart from the screen copy (upside down it would be {upsideDown:0.0})");
            ok &= right;
        }
        // The picture as shown: every cell its own colour (its column in red, its row in green).
        foreach (int rotation in new[] { 2, 3, 4 })
        {
            bool upright = rotation != 3;
            int w = upright ? rows : cols, h = upright ? cols : rows; // the unturned grid
            var unturned = new byte[cols * rows * 3];
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < cols; x++)
                {
                    // Where a point shown at x, y lies in memory, by Microsoft's desktop duplication sample (SetDirtyVert):
                    // turned by 90° shown x = width - 1 - memory y, shown y = memory x; 180° both the other way; 270° shown
                    // x = memory y, shown y = height - 1 - memory x.
                    var (mx, my) = rotation switch { 2 => (y, cols - 1 - x), 3 => (cols - 1 - x, rows - 1 - y), _ => (rows - 1 - y, x) };
                    int at = (my * w + mx) * 3;
                    unturned[at] = (byte)x; unturned[at + 1] = (byte)y;
                }
            var grid = new byte[unturned.Length];
            Effects.ScreenSamplers.Turn(unturned, grid, cols, rows, rotation);
            bool right = Enumerable.Range(0, cols * rows).All(i => grid[i * 3] == i % cols && grid[i * 3 + 1] == i / cols);
            Console.WriteLine($"{(right ? "PASS" : "FAIL")}: a screen turned by {(rotation - 1) * 90}° ({w} x {h} in memory)");
            ok &= right;
        }
        return ok ? 0 : 1;
    }

    /// <summary>
    /// Offline checks of the clean start (see CleanStart): what gets into GearTray's environment and what doesn't, that
    /// .NET and the window's parts work with only that, and the logon task and rights the installer makes. Nothing is
    /// installed and no task is made. (child: the part that runs in the clean environment.)
    /// </summary>
    private static int CleanStartTest(bool child)
    {
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }
        if (child)
        {
            var strangers = CleanStart.Strangers();
            Check(strangers.Count == 0, $"no variables but the allowed ones ({string.Join(", ", strangers)})");
            Check(SystemFonts.MessageBoxFont is not null && Screen.AllScreens.Length > 0, "fonts and screens can be read");
            Check(Directory.Exists(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)) && Directory.Exists(Path.GetTempPath()), "the user's folders are found");
            Check(File.Exists(Path.Combine(Environment.SystemDirectory, "schtasks.exe")), "Windows' folder is found");
            return ok ? 0 : 1;
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var machine = CleanStart.Machine();
        string[] bad = ["DOTNET_GCPath", "DOTNET_GCName", "CORECLR_ENABLE_PROFILING", "CORECLR_PROFILER_PATH", "CORECLR_NOTIFICATION_PROFILERS", "DOTNET_DiagnosticPorts",
                        "DOTNET_STARTUP_HOOKS", "DOTNET_HOST_TRACEFILE", "COMPlus_GCName", "DOTNET_SomethingNew", "TMPDIR", "__COMPAT_LAYER"];
        foreach (string name in bad) machine[name] = @"C:\x\evil.dll";
        machine["Path"] = @"C:\x;" + machine.GetValueOrDefault("Path");
        machine["SystemRoot"] = machine["windir"] = @"C:\x";
        var clean = CleanStart.Variables(machine, profile, Environment.UserName, Environment.UserDomainName);
        Check(!bad.Any(clean.ContainsKey), "variables .NET or Windows act on don't get in, not even the PC's own");
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Check(clean["PATH"].Split(';').All(p => p.StartsWith(windows, StringComparison.OrdinalIgnoreCase)), $"PATH has only Windows' folders ({clean["PATH"]})");
        Check(clean["SystemRoot"] == windows && clean["windir"] == windows, "Windows' folder comes from Windows, not from a variable");
        Check(clean["LOCALAPPDATA"] == Path.Combine(profile, @"AppData\Local") && clean["HOMEDRIVE"] + clean["HOMEPATH"] == profile, "the user's folders come from the profile");
        unsafe
        {
            fixed (char* block = CleanStart.Block(clean))
                Check(CleanStart.Read(block).OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase).SequenceEqual(clean), $"the environment block holds all {clean.Count} variables");
            fixed (char* block = "=C:=C:\\folder\0A=1\0B=x=y\0\0".ToCharArray())
                Check(CleanStart.Read(block) is { Count: 3 } r && r["=C:"] == @"C:\folder" && r["B"] == "x=y", "odd entries are read as Windows means them");
        }

        // The real thing, short of the other account: this exe started with that environment, from a process whose own
        // variables would keep .NET from starting.
        string dir = Directory.CreateTempSubdirectory("geartray-clean-test-").FullName;
        try
        {
            string exe = Environment.ProcessPath!, output = Path.Combine(dir, "child.txt");
            string dll = Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? $"\"{Path.Combine(AppContext.BaseDirectory, "GearTray.dll")}\" " : "";
            var start = new System.Diagnostics.ProcessStartInfo(exe, $"{dll}--clean-start-test child --out \"{output}\"") { UseShellExecute = false, CreateNoWindow = true };
            Environment.SetEnvironmentVariable("DOTNET_GCPath", Path.Combine(dir, "not-there.dll"));
            start.Environment.Clear();
            foreach (var (name, value) in clean) start.Environment[name] = value;
            using var p = System.Diagnostics.Process.Start(start)!;
            Environment.SetEnvironmentVariable("DOTNET_GCPath", null);
            bool ended = p.WaitForExit(60_000);
            if (!ended) p.Kill();
            Check(ended && p.ExitCode == 0, $"GearTray runs with only these variables (exit code {(ended ? p.ExitCode : "none")})");
            if (File.Exists(output)) foreach (string line in File.ReadLines(output).Where(l => l.StartsWith("PASS") || l.StartsWith("FAIL"))) Console.WriteLine("      " + line);

            // The task and the rights the installer gives.
            const string sid = "S-1-5-21-1-2-3-1001", other = "S-1-5-21-1-2-3-1002";
            var task = System.Xml.Linq.XElement.Parse(Elevation.TaskXml(@"PC\some & one", sid, @"C:\Program Files\GearTray\GearTray.exe"));
            string Text(string name) => task.Descendants().Single(e => e.Name.LocalName == name).Value;
            Check(task.Descendants().Last(e => e.Name.LocalName == "UserId").Value == "S-1-5-18" && Text("Command") == @"C:\Program Files\GearTray\GearTray.exe"
                  && Text("Arguments") == $"--start-for {sid}", "the logon task runs the clean start as SYSTEM");
            Check(task.Descendants().First(e => e.Name.LocalName == "LogonTrigger").Value.Contains(@"PC\some & one"), "it runs when this user signs in");
            Check(!task.Descendants().Any(e => e.Name.LocalName == "RunLevel"), "it doesn't ask for the highest rights: a program could run it as you, with them and your variables");
            Check(Elevation.MayRun(Elevation.TaskRights(sid), new(sid)) && !Elevation.MayRun(Elevation.TaskRights(sid), new(other)) && !Elevation.MayRun($"D:(A;;FR;;;{sid})", new(sid)),
                "the installer notices when you couldn't run it");
            var acl = new System.Security.AccessControl.RawSecurityDescriptor(Elevation.TaskRights(sid)).DiscretionaryAcl!.Cast<System.Security.AccessControl.CommonAce>().ToList();
            Check(acl.Count == 3 && acl.Single(a => a.SecurityIdentifier.Value == sid).AccessMask == 0x1200A9 && acl.All(a => a.SecurityIdentifier.Value != other),
                "this user may see and run it, not change it; other users neither");
            var data = Elevation.DataRights(new(sid)).GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Cast<System.Security.AccessControl.FileSystemAccessRule>().ToList();
            Check(data.Count == 3 && (data.Single(a => a.IdentityReference.Value == sid).FileSystemRights & (System.Security.AccessControl.FileSystemRights.Write | System.Security.AccessControl.FileSystemRights.Delete)) == 0
                  && data.Count(a => a.FileSystemRights.HasFlag(System.Security.AccessControl.FileSystemRights.FullControl)) == 2, "the Data folder: this user reads it, only SYSTEM and administrators change it");
            Check(Elevation.DataRights(new(sid)).AreAccessRulesProtected, "and nobody gets in through the rights of Program Files");
            using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            if (!me.IsSystem) Check(CleanStart.Run(sid) == 2, "started by hand, it does nothing");
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (Exception) { } }
        return ok ? 0 : 1;
    }

    /// <summary>Per-key frame check: a rainbow scrolls across keys and underglow for N seconds.</summary>
    private static int FrameTest(DeviceManager mgr, int seconds)
    {
        var kb = Keyboard(mgr);
        using var timer = new TimerResolution();
        var frame = new byte[RazerHuntsmanElite.MatrixRows * RazerHuntsmanElite.MatrixCols * 3];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int frames = 0;
        try
        {
            while (clock.Elapsed.TotalSeconds < seconds)
            {
                double t = clock.Elapsed.TotalSeconds;
                for (int row = 0; row < RazerHuntsmanElite.MatrixRows; row++)
                    for (int col = 0; col < RazerHuntsmanElite.MatrixCols; col++)
                    {
                        double h = (col * 16 + row * 6 + t * 180) % 360;
                        var c = FromHue(h);
                        int o = (row * RazerHuntsmanElite.MatrixCols + col) * 3;
                        frame[o] = c.R; frame[o + 1] = c.G; frame[o + 2] = c.B;
                    }
                mgr.Run(() => { kb.SendFrame(frame); return 0; });
                frames++;
                Thread.Sleep(30);
            }
        }
        finally { mgr.Run(() => { RestoreKeyboardLook(kb, store: false); return 0; }); } // the last rainbow frame would stay otherwise
        Console.WriteLine($"Sent {frames} frames in {clock.Elapsed.TotalSeconds:0.0} s ({frames / clock.Elapsed.TotalSeconds:0} fps)");
        return 0;
    }

    /// <summary>Runs a software effect (ambient or audiometer) for N seconds through the real effect engine.</summary>
    private static int EffectTest(DeviceManager mgr, List<string> a)
    {
        var effect = Enum.Parse<KeyboardEffect>(a[1], ignoreCase: true);
        int seconds = a.Count > 2 ? int.Parse(a[2]) : 8;
        var kb = Keyboard(mgr);
        using var engine = new Effects.EffectEngine(mgr);
        using var hook = new Input.KeyboardHook();
        if (effect == KeyboardEffect.Ripple)
        {
            if (kb.HardwareRipple)
            {
                mgr.Run(() => { kb.ApplyHardwareRipple(Color.DeepSkyBlue, 100, persist: false); return 0; });
                Console.WriteLine("Firmware ripple on: type something.");
                Thread.Sleep(seconds * 1000);
                return 0;
            }
            hook.KeyEvent += (vk, scan, ext, up) =>
            {
                if (!up && HuntsmanLayout.Locate(vk, scan, ext, kb.IsIso) is var (r, c)) engine.KeyPressed(r, c);
            };
            hook.WantKeyEvents = true;
        }
        engine.Start(new KeyboardLighting(effect, Color.DeepSkyBlue, 100), new Effects.AmbientOptions(null, true, 40));
        Thread.Sleep(1500);
        Console.WriteLine($"Effect running: {engine.Status}");
        Thread.Sleep(Math.Max(0, seconds * 1000 - 1500));
        engine.Stop();
        Console.WriteLine("Effect stopped");
        return 0;
    }

    private static Color FromHue(double h)
    {
        double x = 1 - Math.Abs(h / 60 % 2 - 1);
        var (r, g, b) = (int)(h / 60) switch { 0 => (1, x, 0d), 1 => (x, 1, 0d), 2 => (0d, 1, x), 3 => (0d, x, 1d), 4 => (x, 0d, 1d), _ => (1d, 0d, x) };
        return Color.FromArgb((int)(r * 255), (int)(g * 255), (int)(b * 255));
    }

    private static Dictionary<string, string> KeyValues(List<string> a) =>
        a.Skip(1).Select(x => x.Split('=', 2)).ToDictionary(p => p[0].ToLowerInvariant(), p => p.Length > 1 ? p[1] : "");

    private static int MouseCmd(DeviceManager mgr, List<string> a)
    {
        var kv = KeyValues(a);
        var m = Mouse(mgr);
        return mgr.Run(() =>
        {
            var have = m.ReadSettings();
            var want = have.Clone();
            foreach (var (k, v) in kv)
            {
                switch (k)
                {
                    case "dpi1" or "dpi2" or "dpi3" or "dpi4": want.Dpi[k[3] - '1'] = int.Parse(v); break;
                    case "polling": want.PollingHz = int.Parse(v); break;
                    case "debounce": want.DebounceMs = int.Parse(v); break;
                    case "angle": want.AngleSnapping = v == "on"; break;
                    case "lod": want.LiftOffHigh = v == "high"; break;
                    case "sleep": want.SleepMinutes = int.Parse(v); break;
                    case "lowbatt": want.LowBatteryWarning = int.Parse(v); break;
                    case "accel": want.Acceleration = int.Parse(v); break;
                    case "decel": want.Deceleration = int.Parse(v); break;
                    case "angletune": want.AngleTuning = int.Parse(v); break;
                    case "stage": want.ActiveStage = int.Parse(v); break;
                    default: throw new ArgumentException("unknown mouse key " + k);
                }
            }
            m.ApplySettings(want, have);
            var now = m.ReadSettings();
            Console.WriteLine($"Mouse now: DPI {string.Join("/", now.Dpi)}, stage {now.ActiveStage}, polling {now.PollingHz} Hz, button response {now.DebounceMs} ms, " +
                              $"angle snapping {now.AngleSnapping}, angle tuning {now.AngleTuning}, accel {now.Acceleration}, decel {now.Deceleration}, " +
                              $"lift-off {(now.LiftOffHigh ? "high" : "low")}, sleep {now.SleepMinutes} min, low-batt {now.LowBatteryWarning}%");
            return 0;
        });
    }

    private static int HeadsetCmd(DeviceManager mgr, List<string> a)
    {
        var kv = KeyValues(a);
        var h = mgr.Get<ArctisNovaProWireless>() is { Connected: true } hh ? hh : throw new InvalidOperationException("Base station not connected");
        return mgr.Run(() =>
        {
            var have = h.ReadState();
            var want = have.Clone();
            foreach (var (k, v) in kv)
            {
                switch (k)
                {
                    case "noise": want.Noise = v switch { "off" => NoiseMode.Off, "transparency" => NoiseMode.Transparency, "anc" => NoiseMode.NoiseCancelling, _ => throw new ArgumentException(v) }; break;
                    case "transparency": want.TransparencyLevel = int.Parse(v); break;
                    case "sidetone": want.Sidetone = int.Parse(v); break;
                    case "mic": want.MicVolume = int.Parse(v); break;
                    case "micled": want.MicLedBrightness = int.Parse(v); break;
                    case "autooff": want.AutoOffIndex = Array.IndexOf(ArctisNovaProWireless.AutoOffMinutes, int.Parse(v)); break;
                    case "oled": want.OledBrightness = int.Parse(v); break;
                    case "eq": want.EqPreset = int.Parse(v); break;
                    case "eqbands": want.EqPreset = 4; want.EqBandsDb = v.Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray(); break;
                    default: throw new ArgumentException("unknown headset key " + k);
                }
            }
            if (want.AutoOffIndex < 0) throw new ArgumentException("autooff must be 0, 1, 5, 10, 15, 30 or 60");
            h.ApplyState(want, have);
            var now = h.ReadState();
            Console.WriteLine($"Headset now: noise {now.Noise}, transparency {now.TransparencyLevel}, sidetone {now.Sidetone}, mic {now.MicVolume}, " +
                              $"mic LED {now.MicLedBrightness}, EQ {now.EqPreset}, auto-off idx {now.AutoOffIndex}, OLED {now.OledBrightness}");
            return 0;
        });
    }

    /// <summary>
    /// The Shortcuts list: the catalog's rows don't overlap, and key sequences through the ShortcutBlocker reach
    /// Windows or not as the rows say, with the mask key where it's needed. Nothing is typed and no Windows setting
    /// is touched.
    /// </summary>
    private static int ShortcutTest()
    {
        const int Win = 0x5B, RWin = 0x5C, Shift = 0x10, Ctrl = 0x11, Alt = 0x12, D = 0x44, J = 0x4A, W = 0x57, Tab = 0x09, Esc = 0x1B,
                  F1 = 0x70, F2 = 0x71, F4 = 0x73, F23 = 0x86, Calc = 0xB7, Play = 0xB3;
        const int A = Input.Hotkey.Alt, C = Input.Hotkey.Ctrl, S = Input.Hotkey.Shift;
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }

        var catalog = Input.ShortcutCatalog.Windows;
        var twice = catalog.SelectMany(e => e.Combos.Select(c => (c, e.Id))).GroupBy(x => x.c).Where(g => g.Count() > 1).ToList();
        Check(twice.Count == 0, "no key combination is in two rows" + (twice.Count == 0 ? "" : $" ({string.Join(", ", twice.Select(g => $"{g.Key} in {string.Join("+", g.Select(x => x.Id))}"))})"));
        Check(catalog.Select(e => e.Id).Distinct().Count() == catalog.Length, "every row has its own id");
        Check(catalog.Where(e => e.DefaultOff).Count() == catalog.Count(e => !e.Fixed) - 1 && !catalog.Single(e => e.Id == "alt.tab").DefaultOff,
            "everything starts out blocked except Alt+Tab");

        Input.ShortcutRules Rules(Func<Input.ShortcutEntry, bool> blocked) =>
            Input.ShortcutCatalog.Compile(catalog.Select(e => (e, blocked(e))).ToList());
        var defaults = Rules(e => e.DefaultOff);
        var startAllowed = Rules(e => e.DefaultOff && e.Id != Input.ShortcutCatalog.Start);
        var winDAllowed = Rules(e => e.DefaultOff && e.Id != "win.d");
        var none = Rules(_ => false);

        void Case(string what, Input.ShortcutRules rules, bool explorer, params (int vk, bool up, int mods, string expect)[] keys) =>
            CaseWin(what, rules, explorer, null, keys);
        void CaseWin(string what, Input.ShortcutRules rules, bool explorer, Func<int>? winKeysDown, params (int vk, bool up, int mods, string expect)[] keys)
        {
            // mods: Alt/Ctrl/Shift held at that moment. expect: "pass" or "block", "mask" = blocked and the mask key
            // sent, "release" = held back, then the mask key and the release sent (in that order). winKeysDown: what
            // Windows says about the Windows keys (null: not asked, as before).
            var b = new Input.ShortcutBlocker(rules) { WinKeysDown = winKeysDown };
            var got = keys.Select(k => (b.Block(k.vk, k.up, () => k.mods, () => explorer, out var inject), inject) switch
            {
                (true, Input.ShortcutBlocker.Inject.MaskThenRelease) => "release",
                (true, Input.ShortcutBlocker.Inject.Mask) => "mask",
                (true, _) => "block",
                (false, Input.ShortcutBlocker.Inject.None) => "pass",
                _ => "pass+inject (wrong)",
            }).ToList();
            bool good = got.SequenceEqual(keys.Select(k => k.expect));
            Check(good, what + (good ? "" : $" (got {string.Join(' ', got)})"));
        }
        Case("a tap of the Windows key: Start stays closed (release held back, mask sent first)", defaults, false, (Win, false, 0, "pass"), (Win, true, 0, "release"));
        Case("with Start allowed, a tap opens it", startAllowed, false, (Win, false, 0, "pass"), (Win, true, 0, "pass"));
        Case("Win+D: D blocked, the mask key sent once, D's repeats and release blocked", defaults, false,
            (Win, false, 0, "pass"), (D, false, 0, "mask"), (D, false, 0, "block"), (D, true, 0, "block"), (Win, true, 0, "pass"));
        Case("Win+D allowed while the rest is blocked", winDAllowed, false,
            (Win, false, 0, "pass"), (D, false, 0, "pass"), (D, true, 0, "pass"), (Win, true, 0, "release"));
        Case("an unlisted Win+J falls under \"any other Win+key\"", defaults, false,
            (Win, false, 0, "pass"), (J, false, 0, "mask"), (J, true, 0, "block"), (Win, true, 0, "pass"));
        Case("the Copilot key (Win, Shift, F23): Shift goes through, F23 is blocked", defaults, false,
            (Win, false, 0, "pass"), (Shift, false, 0, "pass"), (F23, false, S, "mask"), (F23, true, S, "block"), (Shift, true, S, "pass"), (Win, true, 0, "pass"));
        Case("the Office key (Ctrl, Shift, Alt, then Win): Win never reaches Windows", defaults, false,
            (Ctrl, false, 0, "pass"), (Shift, false, C, "pass"), (Alt, false, C | S, "pass"), (Win, false, 7, "block"),
            (W, false, 7, "pass"), (W, true, 7, "pass"), (Win, true, 7, "block"), (Alt, true, 7, "pass"), (Shift, true, 6, "pass"), (Ctrl, true, 2, "pass"));
        Case("the Office key with Win first: release held back and masked (Start allowed)", startAllowed, false,
            (Win, false, 0, "pass"), (Ctrl, false, 0, "pass"), (Alt, false, C, "pass"), (Shift, false, C | A, "pass"), (Win, true, 7, "release"));
        Case("Alt+Tab keeps working (its default)", defaults, false,
            (Alt, false, 0, "pass"), (Tab, false, A, "pass"), (Tab, true, A, "pass"), (Alt, true, A, "pass"));
        Case("Alt+F4 blocked, with the mask so letting go of Alt opens no menu", defaults, false,
            (Alt, false, 0, "pass"), (F4, false, A, "mask"), (F4, true, A, "block"), (Alt, true, A, "pass"));
        Case("Ctrl+Shift+Esc blocked", defaults, false,
            (Ctrl, false, 0, "pass"), (Shift, false, C, "pass"), (Esc, false, C | S, "block"), (Esc, true, C | S, "block"));
        Case("W held while walking: its repeats under Win are blocked, its release reaches the game", defaults, false,
            (W, false, 0, "pass"), (Win, false, 0, "pass"), (W, false, 0, "mask"), (Win, true, 0, "pass"), (W, false, 0, "pass"), (W, true, 0, "pass"));
        Case("a release missed while Win was held doesn't swallow the next one", defaults, false,
            (Win, false, 0, "pass"), (D, false, 0, "mask"), (Win, true, 0, "pass"), (D, false, 0, "pass"), (D, true, 0, "pass"));
        Case("both Windows keys: blocking lasts until both are up", defaults, false,
            (Win, false, 0, "pass"), (RWin, false, 0, "pass"), (Win, true, 0, "pass"), (D, false, 0, "mask"),
            (D, true, 0, "block"), (RWin, true, 0, "pass"), (D, false, 0, "pass"), (D, true, 0, "pass"));
        Case("Ctrl+F1 and Ctrl+F2 aren't Windows' shortcuts: they pass", defaults, false,
            (Ctrl, false, 0, "pass"), (F1, false, C, "pass"), (F1, true, C, "pass"), (F2, false, C, "pass"), (F2, true, C, "pass"));
        Case("F1 on the desktop or in File Explorer blocked (it opens Bing)", defaults, true, (F1, false, 0, "block"), (F1, true, 0, "block"));
        Case("F1 in a game or any other program passes", defaults, false, (F1, false, 0, "pass"), (F1, true, 0, "pass"));
        Case("Calculator key blocked, Play/Pause passes", defaults, false,
            (Calc, false, 0, "block"), (Calc, true, 0, "block"), (Play, false, 0, "pass"), (Play, true, 0, "pass"));
        Case("with every row allowed nothing is blocked", none, true,
            (Win, false, 0, "pass"), (D, false, 0, "pass"), (D, true, 0, "pass"), (Win, true, 0, "pass"), (Alt, false, 0, "pass"),
            (F4, false, A, "pass"), (F4, true, A, "pass"), (Alt, true, A, "pass"), (F1, false, 0, "pass"), (F1, true, 0, "pass"));
        Case("plain typing passes", defaults, false, (D, false, 0, "pass"), (D, true, 0, "pass"), (Shift, false, 0, "pass"),
            (W, false, S, "pass"), (W, true, S, "pass"), (Shift, true, S, "pass"));
        // The Windows key's release never arrives (Win+L, let go on the lock screen): Windows says it is up, so the
        // next letter is plain typing, not Win+letter. While it is really held, Win+letter stays blocked. (Without
        // Windows asked, the cases above behave as before.)
        CaseWin("Win's release missed, Windows says it's up: the next letter passes", defaults, false, () => 0,
            (Win, false, 0, "pass"), (D, false, 0, "pass"), (D, true, 0, "pass"));
        CaseWin("Win really held (Windows says so): Win+D still blocked", defaults, false, () => 1,
            (Win, false, 0, "pass"), (D, false, 0, "mask"), (D, true, 0, "block"), (Win, true, 0, "pass"));
        return ok ? 0 : 1;
    }

    /// <summary>
    /// The real hook blocking a shortcut, with the mask key: Alt+F24 (nothing uses F24) is made a blocked shortcut and
    /// pressed 25 times as if typed. The hook must answer Windows quickly every time and never be dropped.
    /// </summary>
    private static int ShortcutHookTest()
    {
        const int F24 = 0x87, Alt = 0x12;
        var rules = new Input.ShortcutRules();
        rules.Add(new Input.Hotkey(Input.Hotkey.Alt, F24), blocked: true);
        using var hook = new Input.KeyboardHook();
        hook.Configure(rules, [], []);
        Thread.Sleep(300);
        int c0 = hook.HookCalls;
        for (int i = 0; i < 25; i++)
        {
            Input.MacroPlayer.Key(Alt, false, marked: false);
            Input.MacroPlayer.Key(F24, false, marked: false);
            Input.MacroPlayer.Key(F24, true, marked: false);
            Input.MacroPlayer.Key(Alt, true, marked: false);
            Thread.Sleep(40);
        }
        Thread.Sleep(2500); // time for the watchdog to notice a drop
        int calls = hook.HookCalls - c0;
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }
        Check(calls >= 100, $"the hook saw every key ({calls} calls for 100 key events, plus the mask keys)");
        Check(hook.Reinstalls == 0, $"Windows never dropped the hook ({hook.Reinstalls} times put back)");
        Check(hook.SlowestMs < 50, FormattableString.Invariant($"slowest answer {hook.SlowestMs:0.##} ms (Windows drops a hook that takes too long)"));
        return ok ? 0 : 1;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, System.Text.StringBuilder text, int max);

    /// <summary>
    /// End to end, on the real desktop: with the default rows blocked, a tap of the Windows key and Win+R are typed (as
    /// if on the keyboard) and the window in front is looked at afterwards. Start or the Run box opening means the
    /// shortcut got through; the test closes it again with Esc.
    /// </summary>
    private static int ShortcutLiveTest()
    {
        var catalog = Input.ShortcutCatalog.Windows;
        using var hook = new Input.KeyboardHook();
        hook.Configure(Input.ShortcutCatalog.Compile(catalog.Select(e => (e, e.DefaultOff)).ToList()), [], []);
        Thread.Sleep(300);
        bool ok = true;
        string Front()
        {
            IntPtr w = GetForegroundWindow();
            GetWindowThreadProcessId(w, out uint pid);
            var title = new System.Text.StringBuilder(256);
            GetWindowTextW(w, title, 256);
            string process;
            try { process = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch (Exception) { process = "?"; }
            return $"{process}: \"{title}\"";
        }
        void Try(string what, int[] keys, Func<string, bool> opened)
        {
            string before = Front();
            foreach (int k in keys) Input.MacroPlayer.Key(Math.Abs(k), up: k < 0, marked: false); // negative = release
            Thread.Sleep(900);
            string after = Front();
            bool got = after != before && opened(after);
            if (got) { Input.MacroPlayer.Key(0x1B, false); Input.MacroPlayer.Key(0x1B, true); Thread.Sleep(400); }
            Console.WriteLine($"{(got ? "FAIL" : "PASS")}: {what} {(got ? "got through" : "was blocked")} (in front before: {before}; after: {after})");
            ok &= !got;
        }
        const int Win = 0x5B, R = 0x52;
        Try("a tap of the Windows key (Start)", [Win, -Win], f => f.StartsWith("StartMenuExperienceHost") || f.StartsWith("SearchHost") || f.StartsWith("ShellExperienceHost"));
        Try("Win+R (Run)", [Win, R, -R, -Win], f => f.Contains("\"Run\"") || f.Contains("\"Kør\""));
        Console.WriteLine($"info: hook put back {hook.Reinstalls} times, slowest answer {hook.SlowestMs:0.##} ms");
        return ok ? 0 : 1;
    }

    /// <summary>--shortcuts-preview FILE [dark|light]: the whole Shortcuts list with its defaults, as a picture.</summary>
    private static int ShortcutsPreview(List<string> rest)
    {
        ApplicationConfiguration.Initialize();
        UI.Theme.Set(rest.Count > 2 ? rest[2] == "dark" : null);
        var f = new KeyboardFeatureSettings();
        var rows = Input.ShortcutCatalog.Windows.Select(e => new Input.ShortcutRow(e, f.Choice(e))).ToList();
        using var table = new UI.ShortcutTable();
        table.SetRows(rows);
        using var bmp = table.RenderAll();
        bmp.Save(rest[1], System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine($"Wrote {rest[1]} ({rows.Count} rows)");
        return 0;
    }

    /// <summary>
    /// The keyboard hook's watchdog: the hook is removed behind its back (as Windows does after a timeout), then F24 is
    /// pressed a few times (a key nothing uses). The watchdog must notice and put the hook back, so it sees F24 again.
    /// </summary>
    private static int KeyboardHookTest()
    {
        const int F24 = 0x87;
        using var hook = new Input.KeyboardHook { WantKeyEvents = true };
        void Press(int times) { for (int i = 0; i < times; i++) { Input.MacroPlayer.Key(F24, false); Input.MacroPlayer.Key(F24, true); Thread.Sleep(30); } }
        Thread.Sleep(300);
        int c0 = hook.HookCalls;
        Press(2);
        Thread.Sleep(200);
        bool works = hook.HookCalls > c0;
        Console.WriteLine($"{(works ? "PASS" : "FAIL")}: the hook sees keys ({hook.HookCalls - c0} calls)");
        hook.SimulateDrop();
        Thread.Sleep(2500);
        int c1 = hook.HookCalls;
        Press(4); // raw input still gets these: the watchdog should put the hook back
        Thread.Sleep(300);
        int c2 = hook.HookCalls;
        Press(2);
        Thread.Sleep(300);
        bool back = hook.HookCalls > c2;
        Console.WriteLine($"info: {c2 - c1} hook calls after the drop (the first key events go unseen until the watchdog steps in)");
        Console.WriteLine($"{(back ? "PASS" : "FAIL")}: the hook was put back and sees keys again ({hook.HookCalls - c2} calls)");
        bool own = false;
        var window = new Thread(() => own = OwnWindowHookTest(hook));
        window.SetApartmentState(ApartmentState.STA);
        window.Start();
        window.Join();
        return works && back && own ? 0 : 1;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    /// <summary>
    /// The hook while one of GearTray's own windows is in front, where Windows doesn't call it as long as GearTray also
    /// takes raw keyboard input (see KeyboardHook): it must see keys there, record a macro, leave a key alone that is being
    /// chosen in a "press a key" box, and be watched again once another window is in front. A small window opens for a few
    /// seconds and F23 / F24 (keys nothing uses) are pressed as if typed.
    /// </summary>
    private static bool OwnWindowHookTest(Input.KeyboardHook hook)
    {
        const int F23 = 0x86, F24 = 0x87;
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }
        void Wait(int ms) { for (long end = Environment.TickCount64 + ms; Environment.TickCount64 < end; Thread.Sleep(5)) Application.DoEvents(); }
        void Tap(int vk, int times = 1) { for (int i = 0; i < times; i++) { Input.MacroPlayer.Key(vk, false, marked: false); Wait(15); Input.MacroPlayer.Key(vk, true, marked: false); Wait(15); } Wait(150); }

        ApplicationConfiguration.Initialize();
        var box = new UI.KeyCaptureBox { Location = new Point(20, 50) };
        var plain = new Button { Text = "GearTray", Location = new Point(210, 48) };
        using var form = new Form { Text = "GearTray keyboard hook test", Size = new Size(420, 150), TopMost = true, StartPosition = FormStartPosition.CenterScreen };
        form.Controls.AddRange([plain, box, new Label { Text = "Closes by itself. Please don't type.", AutoSize = true, Location = new Point(20, 18) }]);
        form.Show();
        for (int i = 0; i < 20 && GetForegroundWindow() != form.Handle; i++)
        {
            Input.MacroPlayer.Key(F24, false); Input.MacroPlayer.Key(F24, true); // whoever sent the last input may come to the front
            SetForegroundWindow(form.Handle);
            Wait(100);
        }
        if (GetForegroundWindow() != form.Handle) { Check(false, "the test window couldn't be brought to the front: nothing tested there"); return false; }
        plain.Select();
        Wait(200);

        int put = hook.Reinstalls, c0 = hook.HookCalls;
        Check(!hook.Watching, "raw input is off while a GearTray window is in front");
        Tap(F24, 10);
        Check(hook.HookCalls - c0 >= 20, $"the hook sees keys in GearTray's own window ({hook.HookCalls - c0} calls for 20 key events)"); // more: a key really typed

        var recorded = new List<(int Vk, bool Up)>();
        hook.StartRecording((vk, up) => { lock (recorded) recorded.Add((vk, up)); });
        Tap(F24); Tap(F23);
        hook.StopRecording();
        Check(recorded.SequenceEqual([(F24, false), (F24, true), (F23, false), (F23, true)]), $"a macro can be recorded there ({recorded.Count} of 4 key events)");

        // F24 remapped to F23: elsewhere it arrives as F23, in a "press a key" box as itself, and nothing stays held down.
        hook.Configure(null, [new Input.KeyRemap(F24, F23)], []);
        box.Select();
        Wait(100);
        Tap(F24);
        Check(box.Vk == F24, $"a remapped key can be chosen in a \"press a key\" box ({Input.KeyNames.Name(box.Vk)})");
        Input.MacroPlayer.Key(F24, false, marked: false); Wait(50); // pressed in the box …
        plain.Select(); Wait(100);
        Input.MacroPlayer.Key(F24, true, marked: false); Wait(100); // … let go outside it
        Check((GetAsyncKeyState(F24) & 0x8000) == 0 && (GetAsyncKeyState(F23) & 0x8000) == 0, "a key chosen and let go outside the box isn't left held down");
        Input.MacroPlayer.Key(F24, false, marked: false); Wait(50); // the other way round: held (as F23) before the box …
        bool asOther = (GetAsyncKeyState(F23) & 0x8000) != 0;
        box.Select(); Wait(100);
        Input.MacroPlayer.Key(F24, false, marked: false); Wait(50); // … repeating in it …
        Input.MacroPlayer.Key(F24, true, marked: false); Wait(100); // … and let go
        Check(asOther && (GetAsyncKeyState(F24) & 0x8000) == 0 && (GetAsyncKeyState(F23) & 0x8000) == 0, "nor is a remapped one held since before the box was clicked");
        plain.Select(); Wait(100);
        hook.Configure(null, [], []);

        form.WindowState = FormWindowState.Minimized; // another window comes to the front
        Wait(500);
        if (GetForegroundWindow() != form.Handle) Check(hook.Watching, "the watchdog listens again once another window is in front");
        Wait(2200);
        Check(hook.Reinstalls == put, $"the hook wasn't taken for removed ({hook.Reinstalls - put} times put back)");
        Console.WriteLine($"info: slowest answer {hook.SlowestMs:0.##} ms, {hook.HookErrors} errors");
        form.Close();
        return ok;
    }

    private static readonly (int Vk, int Screen)[] ScreenKeys = [(0x2C, 1), (0x91, 2), (0x13, 3)]; // Print Screen, Scroll Lock, Pause

    /// <summary>
    /// Print Screen, Scroll Lock and Pause become screen keys 1, 2 and 3, in place of the older screen macros (switch
    /// to the other screen, show both). Run while GearTray is stopped, so its next start reads it. Changes nothing when
    /// one of those keys already starts another kind of macro.
    /// </summary>
    private static int ScreenKeysSetup()
    {
        if (NotTheInstalledOnes("settings") || OtherGearTrayRunning("it would save its own settings over this change")) return 1;
        var s = SettingsStore.Load<AppSettings>();
        var macros = s.KeyboardFeatures.Macros;
        bool Plain(Input.Macro m) => !m.Ctrl && !m.Shift && !m.Alt;
        if (macros.FirstOrDefault(m => Plain(m) && !m.IsScreenAction && ScreenKeys.Any(k => k.Vk == m.TriggerVk)) is { } taken)
        {
            Console.WriteLine($"{Input.KeyNames.Name(taken.TriggerVk)} already starts \"{taken.Name}\": nothing changed");
            return 1;
        }
        var old = macros.Where(m => m.IsScreenAction).ToList();
        foreach (var m in old) macros.Remove(m);
        foreach (var (vk, screen) in ScreenKeys) macros.Add(new Input.Macro { Name = $"Screen {screen}", TriggerVk = vk, Screen = screen });
        if (!SettingsStore.Save(s)) { Console.WriteLine($"{SettingsStore.FilePath} couldn't be written: nothing changed"); return 1; }
        Console.WriteLine($"Removed: {(old.Count == 0 ? "nothing" : string.Join("; ", old))}");
        Console.WriteLine($"Saved to {SettingsStore.FilePath}. Macros now: {string.Join("; ", macros)}");
        return 0;
    }

    /// <summary>Offline checks: keys held together, screen numbering, and the desktop positions when screens go off.</summary>
    private static int ScreenKeysTest()
    {
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }

        // "Keep this screen?": where it goes back to when nobody answers.
        Displays.Monitor Mon(uint id) => new($"screen {id}", true, default, id, 60);
        Displays.Monitor screenA = Mon(1), screenB = Mon(2), screenC = Mon(3);
        Check(Displays.WayBack([screenB], [screenA], null) is [var first] && first == screenA, "from A to B: back to A");
        Check(Displays.WayBack([screenA], [screenB], [screenA]) is null, "B was dark and A's key is pressed: A is back, nothing to ask");
        Check(Displays.WayBack([screenA, screenC], [screenB], [screenA]) is null, "or A together with C");
        Check(Displays.WayBack([screenC], [screenB], [screenA]) is [var home] && home == screenA, "from the dark B on to C: back to A, not to B");

        // A macro recorded with a key still down lets go of it at the end.
        Input.MacroStep Down(int vk) => new(vk, false, 0);
        Input.MacroStep Up(int vk) => new(vk, true, 0);
        Check(Input.MacroPlayer.LeftDown([Down(0xA0), Down(0x41), Up(0x41)]).SequenceEqual([0xA0]), "a macro that ends with Shift down lets go of Shift");
        Check(Input.MacroPlayer.LeftDown([Down(0x41), Down(0x41), Up(0x41), Down(0x42), Up(0x42)]).Count == 0, "one that lets go of everything needs nothing");

        // held together or tapped one after another; shown 1 s after the last key is let go
        const int W = Input.ScreenChord.Wait;
        var c = new Input.ScreenChord();
        c.Down(0x2C, 1, 1000);
        Check(c.Up(0x2C, 1100) && c.Due(1100 + W - 1) is null && c.Due(1100 + W) is [1], "Print Screen alone: screen 1, a second after letting go");
        c.Down(0x2C, 1, 5000); c.Down(0x91, 2, 5050);
        Check(!c.Up(0x2C, 5100), "Print Screen let go while Scroll Lock is still held: nothing yet");
        Check(c.Up(0x91, 5150) && c.Due(5150 + W) is [1, 2], "then Scroll Lock let go: screens 1-2");
        c.Down(0x13, 3, 10000); c.Up(0x13, 10080);
        c.Down(0x2C, 1, 10700); // tapped 0.6 s later
        Check(c.Due(10080 + W) is null, "a second key tapped within the second: not shown yet");
        c.Up(0x2C, 10780);
        Check(c.Due(10780 + W) is [1, 3], "Pause, then Print Screen tapped: screens 1-3");
        c.Down(0x91, 2, 20000); c.Down(0x91, 2, 20500); c.Down(0x91, 2, 20533); c.Down(0x2C, 1, 20600); c.Down(0x13, 3, 20610);
        c.Up(0x91, 20700); c.Up(0x2C, 20710); c.Up(0x13, 20720);
        Check(c.Due(20720 + W) is [1, 2, 3], "all three, Scroll Lock held long enough to repeat: 1-2-3");
        c.Down(0x2C, 1, 30000); // its release never arrives
        c.Down(0x13, 3, 34000);
        Check(c.Up(0x13, 34100) && c.Due(34100 + W) is [3], "a key whose release got lost is forgotten after 2 s");
        Check(!c.Up(0x2C, 36000) && c.Due(37000) is null, "and its late release does nothing");
        c.Down(0x91, 2, 40000); c.Up(0x91, 40100);
        Check(c.Due(40100 + W) is [2] && c.Due(40100 + 2 * W) is null, "shown once, not again");
        c.Down(0x2C, 1, 50000); c.Up(0x2C, 50100);
        c.Down(0x13, 3, 50100 + W + 500); c.Up(0x13, 50100 + W + 600);
        Check(c.Due(50100 + W + 600 + W) is [3], "a key pressed after the second (its switch missed by the timer): a new switch");

        // numbering
        Displays.Monitor M(string name, bool on, int x, uint id) => new(name, on, default, id, 60, @"\\?\" + name, x, 0, 1000, 1000);
        var aoc = M("AOC", true, 0, 1); var msi = M("MSI", true, -3440, 2); var asus = M("ASUS", true, 2560, 3);
        var slots = Displays.Slots([aoc, msi, asus], [], out bool learned);
        Check(learned && slots.Select(m => m!.Name).SequenceEqual(["MSI", "AOC", "ASUS"]), "all on: numbered left to right by place, and learned");
        string[] order = slots.Select(m => m!.Id).ToArray();
        slots = Displays.Slots([aoc with { Active = false }, msi, asus with { Active = false }], order, out learned);
        Check(!learned && slots.Select(m => m?.Name).SequenceEqual(["MSI", "AOC", "ASUS"]), "some off: the learned order");
        slots = Displays.Slots([aoc, msi with { Active = false }], order, out learned);
        Check(!learned && slots.Select(m => m?.Name).SequenceEqual(["MSI", "AOC", null]), "one unplugged: the others keep their numbers");
        slots = Displays.Slots([aoc, msi], order, out learned);
        Check(!learned && slots[2] is null, "fewer screens than learned, all on: not learned again");
        slots = Displays.Slots([aoc with { Active = false }, msi with { Active = false }, M("New", true, 0, 9)], order[..2], out _);
        Check(slots.Select(m => m?.Name).SequenceEqual(["MSI", "AOC", "New"]), "a screen never seen all on with the others goes last");

        // closing gaps: 1 = MSI 3440 wide at 0,0 (main), 2 = AOC 2560, 3 = ASUS turned 1440x2560
        var p = Displays.Compact([(0, 0, 3440, 1440), (6000, -560, 1440, 2560)]);
        Check(p is [(0, 0), (3440, -560)], $"1-3: screen 3 moves left against screen 1 ({string.Join(" ", p)})");
        p = Displays.Compact([(3440, 0, 2560, 1440), (6000, -560, 1440, 2560)]);
        Check(p is [(0, 0), (2560, -560)], $"2-3 with the main screen gone: the same-size upright one doesn't become main ({string.Join(" ", p)})");
        p = Displays.Compact([(-2560, 0, 2560, 1440), (0, 0, 3440, 1440)]);
        Check(p is [(-2560, 0), (0, 0)], "nothing gone: nothing moves");

        // the Screen keys block: which macros it shows, and what it saves
        Input.Macro Key(string name, int vk, int screen, bool on = true) => new() { Name = name, TriggerVk = vk, Screen = screen, Enabled = on };
        var text = new Input.Macro { Name = "Text", TriggerVk = 0x70, Text = "hello" };
        var older = new Input.Macro { Name = "Both", TriggerVk = 0x71, BothScreens = true };
        Input.Macro s1 = Key("Screen 1", 0x2C, 1), s2off = Key("Off", 0x72, 2, on: false), s2 = Key("Mine", 0x91, 2);
        s1.Ctrl = true;
        List<Input.Macro> saved = [text, s2off, s1, s2, older];
        Check(Input.Macro.KeyOfScreen(saved, 1) == s1 && Input.Macro.KeyOfScreen(saved, 2) == s2 && Input.Macro.KeyOfScreen(saved, 3) is null, "each screen's key, not one that's off");
        List<Input.Macro> others = [text, s2off, older];
        var same = Input.Macro.WithScreenKeys([(s1, 0x2C), (s2, 0x91), (null, 0)], others);
        Check(same.Count == 5 && saved.All(same.Contains) && s1.Ctrl, "nothing changed: every macro is kept as it was");
        var changed = Input.Macro.WithScreenKeys([(s1, 0x73), (s2, 0), (null, 0x13)], others);
        Check(changed.Count == 5 && changed[0] is { Screen: 1, TriggerVk: 0x73, Ctrl: true, Enabled: true } && changed[1] is { Screen: 3, TriggerVk: 0x13, Name: "Screen 3", Enabled: true }
              && !changed.Contains(s2) && s1.TriggerVk == 0x2C, "another key, no key and a new key; the ones in use don't change before Apply");
        Check(Input.Macro.Clash(changed) is null && Input.Macro.Clash([.. changed, Key("Again", 0x13, 2)]) is not null
              && Input.Macro.Clash([.. changed, Key("Again", 0x13, 2, on: false)]) is null, "one key for two things is noticed, unless one of them is off");
        return ok ? 0 : 1;
    }

    /// <summary>
    /// Recovery paths that can't wait for the real thing: the GPU library and PawnIO let go of and set up again (as
    /// after a driver update), and the keyboard's connection reported dead (as after a too-fast replug).
    /// </summary>
    private static int RecoveryTest()
    {
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }

        PcStats.Read();
        var before = PcStats.Read();
        PcStats.SimulateGpuLoss();
        var during = PcStats.Read();
        PcStats.RetryNowForTest();
        var after = PcStats.Read();
        Check(before.Gpu is not null && after.Gpu is not null && after.GpuTemp is not null,
            $"GPU stats come back after NVML is let go of (before {before.GpuTemp} °C, while gone {during.GpuTemp?.ToString() ?? "none"}, after {after.GpuTemp} °C)");

        double? t0 = CpuTemperature.Read();
        CpuTemperature.SimulateLoss();
        double? t1 = CpuTemperature.Read();
        Check(t0 is not null && t1 is not null, $"CPU temperature comes back after PawnIO is closed ({t0:0.#} → {t1:0.#} °C)");

        using var mgr = DeviceManager.CreateDefault();
        mgr.RescanAsync().Wait();
        var kb = mgr.Get<RazerHuntsmanElite>();
        if (kb is not { Connected: true }) { Console.WriteLine("SKIP: keyboard not connected"); return ok ? 0 : 1; }
        var info = HidEnumerator.Enumerate((v, p) => kb.Matches(v, p)).First();
        bool g0 = mgr.Run(() => kb.GetGameMode());
        HidConnection.SimulateLost(info);
        Thread.Sleep(1500);
        bool g1 = mgr.Run(() => kb.GetGameMode());
        Check(kb.Connected && g0 == g1, "the keyboard is opened again after its connection is reported dead, and answers");
        return ok ? 0 : 1;
    }
}
