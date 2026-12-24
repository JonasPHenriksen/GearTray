using System.Diagnostics;
using GearTray.Input;
using GearTray.Util;

namespace GearTray;

/// <summary>HDR in games from the command line: the list, what a game's start looks like from here, the switch itself, and the offline checks.</summary>
internal static partial class Cli
{
    /// <summary>--hdr: the main screen's HDR, the installed games and what GearTray does for each. ask: also asks the stores now. Only reads.</summary>
    private static int HdrList(bool ask)
    {
        string installed = Path.Combine(Elevation.DataDir, "hdr-games.json");
        var hdr = new GameHdr(File.Exists(installed) ? installed : Path.Combine(Log.Directory, "hdr-games.json"), p => GameDetector.IsGamePath(p, [], []), p => GameDetector.IsNoGame(p, []), readOnly: true);
        foreach (var s in Displays.Screens()) Console.WriteLine($"  {s.Name}{(s.Main ? " (main)" : "")}: HDR {s.Hdr switch { true => "on", false => "off", _ => "not possible" }}, {s.Hz} Hz");
        var watch = Stopwatch.StartNew();
        hdr.Refresh();
        Console.WriteLine($"  HDR in games is {(hdr.Automatic ? "on" : "off")}; games found in {watch.ElapsedMilliseconds} ms:");
        int failed = 0;
        foreach (var g in hdr.Games())
        {
            string store = g.Listed switch { true => "listed", false => "not listed", _ => g.Checked is null ? "not looked up yet" : "no store knows it" };
            if (ask)
                try { store = HdrLookup.AskAsync(g).GetAwaiter().GetResult() switch { true => "listed", false => "not listed", _ => "no store knows it" }; }
                catch (Exception ex) { failed++; store = "look-up failed: " + ex.Message; }
            Console.WriteLine($"  {(g.On() ? "[x]" : "[ ]")} {g.Name,-34} HDR {store}{(g.Choice is bool c ? $"; you chose {(c ? "on" : "off")}" : "")}  ({(g.Steam is int id ? $"Steam {id}" : g.Store ?? (g.Folder.Length > 0 ? g.Folder : g.Exe))})");
        }
        return failed == 0 ? 0 : 1;
    }

    /// <summary>
    /// --hdr-watch SECONDS: when each sign of a starting game comes: Steam's note, its first program, its window in front. Only
    /// reads. For seeing how much time there is to switch HDR before a game looks for it.
    /// </summary>
    private static int HdrWatch(int seconds)
    {
        var pc = new WindowsPc();
        var games = InstalledGames.Scan();
        var known = pc.Processes().ToHashSet();
        int steam = pc.SteamRunning();
        uint front = 0;
        bool? hdr = null;
        Console.WriteLine($"Watching for {seconds} s: start a game now.");
        var clock = Stopwatch.StartNew();
        long screenAt = -1000;
        void Say(string what) => Console.WriteLine($"{clock.Elapsed.TotalSeconds,8:0.000} s  {what}");
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            int now = pc.SteamRunning();
            if (now != steam) Say(now == 0 ? "Steam: no game" : $"Steam: {games.FirstOrDefault(g => g.Steam == now)?.Name ?? now.ToString()}");
            steam = now;
            var running = pc.Processes().ToHashSet();
            foreach (uint pid in running.Where(p => !known.Contains(p)))
                if (pc.PathOf(pid) is { } path && games.FirstOrDefault(g => InstalledGames.Has(g, path)) is { } game)
                {
                    using var p = Process.GetProcessById((int)pid);
                    Say($"program: {Path.GetFileName(path)} of {game.Name}, seen {(DateTime.Now - p.StartTime).TotalMilliseconds:0} ms after it started{(InstalledGames.IsHelper(path) ? " (a helper)" : "")}");
                }
            known = running;
            if (pc.WholeScreen() is var (pid2, path2) && pid2 != front) { front = pid2; Say($"fills the screen: {Path.GetFileName(path2)}"); }
            if (clock.ElapsedMilliseconds - screenAt >= 500)
            {
                screenAt = clock.ElapsedMilliseconds;
                if (pc.Screens().FirstOrDefault(s => s.Main) is { } main && main.Hdr != hdr) { hdr = main.Hdr; Say($"{main.Name}: HDR {(hdr == true ? "on" : "off")}, {main.Hz} Hz"); }
            }
            Thread.Sleep(50);
        }
        return 0;
    }

    /// <summary>--hdr-switch-test: the main screen's HDR switched to the other state and back, with how long it takes and what the refresh rate does. The screen goes black for a moment.</summary>
    private static int HdrSwitchTest()
    {
        var pc = new WindowsPc();
        Displays.ScreenInfo Main() => pc.Screens().First(s => s.Main);
        var before = Main();
        if (before.Hdr is not bool was) { Console.WriteLine($"{before.Name}, the main screen, has no HDR."); return 1; }
        Console.WriteLine($"{before.Name}: HDR {(was ? "on" : "off")}, {before.Hz} Hz");
        bool ok = true;
        foreach (bool on in new[] { !was, was })
        {
            var watch = Stopwatch.StartNew();
            try { pc.SetHdr(before, on); }
            catch (Exception ex) { Console.WriteLine($"HDR {(on ? "on" : "off")}: {ex.Message}"); ok = false; }
            long took = watch.ElapsedMilliseconds;
            Thread.Sleep(4000); // settled, and long enough to see
            var now = Main();
            Console.WriteLine($"HDR {(now.Hdr == true ? "on" : "off")} after {took} ms, {now.Hz} Hz, offering {string.Join(", ", now.Rates)} Hz");
            ok &= now.Hdr == on && PcSettings.Near(now.Hz, before.Hz);
        }
        Console.WriteLine(ok ? "HDR switches, and the refresh rate stays." : "Not as it should be: see above.");
        return ok ? 0 : 1;
    }

    /// <summary>A made-up PC: its screens, programs and clock.</summary>
    private sealed class FakePc : IHdrPc
    {
        public long Now { get; set; } = 1_000_000;
        public List<Displays.ScreenInfo> All = [Screen("OLED", true, false), Screen("Second", false, null)];
        public Dictionary<uint, string?> Running = new() { [4] = null, [100] = @"C:\Windows\explorer.exe" };
        public int Steam;
        public (uint, string)? Whole;
        public string[]? Holders = [];
        public int Refuse;
        public readonly List<string> Log = [];

        public static Displays.ScreenInfo Screen(string name, bool main, bool? hdr) => new(name, name, @"\\.\" + name, 3440, 1440, 175, [175, 60], main, hdr);
        public IReadOnlyList<Displays.ScreenInfo> Screens() => [.. All];
        public void SetHdr(Displays.ScreenInfo screen, bool on)
        {
            if (Refuse-- > 0) throw new InvalidOperationException("not now");
            Set(screen.Key, on);
            Log.Add($"{screen.Key} {(on ? "on" : "off")}");
        }
        public void Set(string key, bool on) { int i = All.FindIndex(s => s.Key == key); All[i] = All[i] with { Hdr = on }; }
        public IReadOnlyCollection<uint> Processes() => Running.Keys;
        public string? PathOf(uint pid) => Running.GetValueOrDefault(pid);
        public bool Runs(string exe) => Running.Values.Any(p => p is not null && Path.GetFileName(p).Equals(exe, StringComparison.OrdinalIgnoreCase));
        public int SteamRunning() => Steam;
        public (uint Pid, string Path)? WholeScreen() => Whole;
        public Task<string[]?> DisplayHolders() => Task.FromResult(Holders);
        public string Take() { string all = string.Join(", ", Log); Log.Clear(); return all; }
    }

    private static int HdrTest()
    {
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }
        string dir = Directory.CreateTempSubdirectory("geartray-hdr-test-").FullName, file = Path.Combine(dir, "hdr-games.json");
        try
        {
            // ---------- what's installed ----------
            string steam = Path.Combine(dir, "Steam"), other = Path.Combine(dir, "Other library"), apps = Path.Combine(steam, "steamapps");
            void Manifest(string library, int id, string name, string folder, bool there = true)
            {
                Directory.CreateDirectory(Path.Combine(library, "steamapps"));
                if (there) Directory.CreateDirectory(Path.Combine(library, "steamapps", "common", folder));
                File.WriteAllText(Path.Combine(library, "steamapps", $"appmanifest_{id}.acf"), $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"name\"\t\t\"{name}\"\n\t\"installdir\"\t\t\"{folder}\"\n}}\n");
            }
            Manifest(steam, 10, "Listed™ Game", "Listed");
            Manifest(steam, 20, "Plain \\\"Quoted\\\" Game", "Plain");
            Manifest(steam, 228980, "Steamworks Common Redistributables", "Steamworks Shared");
            Manifest(steam, 30, "Gone", "Gone", there: false);
            Manifest(other, 40, "Elsewhere", "Elsewhere");
            File.WriteAllText(Path.Combine(apps, "appmanifest_50.acf"), "\"appid\" \"50\" \"name\" \"Out\" \"installdir\" \"..\\\\..\\\\Windows\"");
            File.WriteAllText(Path.Combine(apps, "appmanifest_60.acf"), "\"appid\" \"60\" \"name\" \"Large\" \"installdir\" \"Listed\"" + new string(' ', 1 << 21));
            string Vdf(string path) => path.Replace("\\", "\\\\");
            File.WriteAllText(Path.Combine(apps, "libraryfolders.vdf"), $"\"libraryfolders\"\n{{\n \"0\" {{ \"path\" \"{Vdf(steam)}\" }}\n \"1\" {{ \"path\" \"{Vdf(other)}\" }}\n \"2\" {{ \"path\" \"\\\\\\\\server\\\\share\" }}\n}}");
            var found = InstalledGames.Steam(steam).ToList();
            Check(found.Select(g => $"{g.Key} {g.Name}").Order(StringComparer.Ordinal).SequenceEqual(["steam:10 Listed™ Game", "steam:20 Plain \"Quoted\" Game", "steam:40 Elsewhere"]),
                "Steam: the games in every library; not its shared parts, one that isn't there, a folder outside, an oversized file or a network drive");
            Check(!InstalledGames.OnThisPc(@"\\server\share\x") && !InstalledGames.OnThisPc(@"C:\a\..\b") && !InstalledGames.OnThisPc("relative") && !InstalledGames.OnThisPc(@"\\?\C:\x") && InstalledGames.OnThisPc(@"D:\Games\X"), "only plain paths on this PC's drives");

            string epic = Directory.CreateDirectory(Path.Combine(dir, "Epic")).FullName, epicGame = Directory.CreateDirectory(Path.Combine(dir, "Games", "EpicOne")).FullName;
            string Item(string name, string app, string main) => System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { ["DisplayName"] = name, ["AppName"] = app, ["MainGameAppName"] = main, ["InstallLocation"] = epicGame.Replace('\\', '/'), ["bIsIncompleteInstall"] = false });
            File.WriteAllText(Path.Combine(epic, "a.item"), Item("Its add-on", "addon", "one"));
            File.WriteAllText(Path.Combine(epic, "b.item"), Item("Epic One", "one", "one"));
            File.WriteAllText(Path.Combine(epic, "c.item"), "{ cut off");
            Check(InstalledGames.Epic(epic).ToList() is [{ Name: "Epic One", Steam: null }], "Epic: the game, not its add-on or a broken file");
            string xbox = Path.Combine(dir, "XboxGames");
            Directory.CreateDirectory(Path.Combine(xbox, "GameSave"));
            string content = Directory.CreateDirectory(Path.Combine(xbox, "Some Game", "Content")).FullName;
            File.WriteAllText(Path.Combine(content, "MicrosoftGame.config"), "<?xml version=\"1.0\"?><Game configVersion=\"1\"><StoreId>9pp5g1f0c2b6</StoreId><ShellVisuals DefaultDisplayName=\"Some Game: Deluxe\" /></Game>");
            Check(InstalledGames.Xbox(xbox).ToList() is [{ Name: "Some Game: Deluxe", Store: "9PP5G1F0C2B6" }] && InstalledGames.XboxConfig("<Game><StoreId>../../x</StoreId><ShellVisuals DefaultDisplayName=\"ms-resource:x\"/></Game>") == ("", null),
                "the Xbox app: name and store id; a folder that isn't a game, and an id that isn't one, are left out");
            Check(InstalledGames.IsHelper(@"C:\g\UnityCrashHandler64.exe") && InstalledGames.IsHelper(@"C:\g\unins000.exe") && !InstalledGames.IsHelper(@"C:\g\start_protected_game.exe") && !InstalledGames.IsHelper(@"C:\g\re4.exe"), "a crash reporter isn't the game; its protected start is");
            Check(GameDetector.LibraryGameFolder(@"D:\SteamLibrary\steamapps\common\ELDEN RING\Game\eldenring.exe") == @"D:\SteamLibrary\steamapps\common\ELDEN RING" && GameDetector.LibraryGameFolder(@"C:\x\y.exe") is null
                  && GameDetector.IsNoGame(@"C:\Steam\steamapps\common\wallpaper_engine\wallpaper64.exe", []) && GameDetector.IsNoGame(@"C:\g\tool.exe", ["Tool"]) && !GameDetector.IsNoGame(@"C:\g\tool.exe", []), "a game's folder, and what's never a game");

            // ---------- the stores' answers ----------
            string Steam(string data) => "{\"10\":{\"success\":true,\"data\":" + data + "}}";
            Check(HdrLookup.FromSteam(Steam("""{"categories":[{"id":2,"description":"Single-player"},{"id":61,"description":"HDR available"}]}"""), 10) == true
                  && HdrLookup.FromSteam(Steam("""{"categories":[{"id":2}]}"""), 10) == false && HdrLookup.FromSteam(Steam("[]"), 10) == false && HdrLookup.FromSteam("""{"10":{"success":false}}""", 10) is null, "Steam: listed, not listed, no features at all, not in the store");
            string search = """{"total":3,"items":[{"type":"app","name":"Beat Saber - \"Wake Up\"","id":1},{"type":"sub","name":"Alan Wake 2","id":2},{"type":"app","name":"ALAN WAKE™ 2","id":3}]}""";
            Check(HdrLookup.Find(search, "Alan Wake 2") == 3 && HdrLookup.Find(search, "Alan Wake") is null && HdrLookup.Find("""{"total":0,"items":[]}""", "X") is null, "by name: only exactly that game, however it's written");
            string Microsoft(string platforms) => $$$"""{"Products":[{"ProductId":"9PP5G1F0C2B6","Properties":{"Attributes":[{"Name":"Capability4k","ApplicablePlatforms":["Desktop"]},{"Name":"CapabilityHDR","ApplicablePlatforms":[{{{platforms}}}]}]}}]}""";
            Check(HdrLookup.FromMicrosoft(Microsoft("\"Desktop\",\"Xbox\""), "9PP5G1F0C2B6") == true && HdrLookup.FromMicrosoft(Microsoft("\"Xbox\""), "9PP5G1F0C2B6") == false && HdrLookup.FromMicrosoft("""{"Products":[]}""", "9PP5G1F0C2B6") is null, "Microsoft: HDR on the PC counts, on the Xbox alone it doesn't");
            string Refused(string json) { try { HdrLookup.FromSteam(json, 10); return "taken"; } catch (InvalidDataException) { return "refused"; } }
            Check(new[] { "<html>", "{}", "[]", "null", """{"10":{"success":"yes"}}""", Steam("""{"categories":[{"id":"61"}]}""") }.All(j => Refused(j) == "refused"), "anything else isn't an answer");

            // ---------- a PC to switch ----------
            var pc = new FakePc();
            List<HdrGame> Installed() => InstalledGames.Steam(steam).ToList();
            string Exe(string game, string exe = "game.exe") => Path.Combine(game == "Elsewhere" ? other : steam, "steamapps", "common", game, exe);
            int asked = 0;
            string? store = null; // why the store doesn't answer
            Task<bool?> AskStore(HdrGame g) { asked++; return store is null ? Task.FromResult<bool?>(g.Steam == 10 ? true : g.Steam is null ? null : false) : throw new HttpRequestException(store); }
            GameHdr New() => new(file, p => p.Contains("steamapps") || p.Contains("Mystery"), p => p.Contains("NeverAGame"), pc: pc, scan: Installed, ask: AskStore);
            var hdr = New();
            hdr.Refresh();
            var without = new List<string>();
            hdr.RanWithout += g => without.Add(g.Name);
            void Pass(double seconds) { for (double t = 0; t < seconds; t += 0.25) { pc.Now += 250; hdr.Step(); } }
            var today = new DateTime(2026, 12, 23);

            hdr.Step();
            pc.Running[200] = Exe("Listed");
            Check(hdr.Step() == -1 && pc.Take() == "", "switched off (as it comes): nothing happens, and nothing is watched");
            hdr.LookUpAsync(today, 0).Wait();
            Check(asked == 0, "nor is any store asked");
            pc.Running.Remove(200);
            pc.Set("OLED", true);
            hdr.SetAutomatic(true);
            hdr.LookUpAsync(today, 0).Wait();
            Check(asked == 3 && hdr.Games().Single(g => g.Listed == true).Name == "Listed™ Game" && hdr.Games().Count == 3, "switched on: each game is looked up");
            Pass(1);
            Check(pc.Take() == "OLED off", "and HDR goes off on the desktop");
            hdr.LookUpAsync(today.AddDays(59), 0).Wait();
            Check(asked == 3, "each game only once");
            hdr.LookUpAsync(today.AddDays(61), 0).Wait();
            Check(asked == 5, "one without HDR again after two months");

            pc.Running[200] = Exe("Listed");
            Pass(0.5);
            Check(pc.Take() == "OLED on" && hdr.Now is { Reason: "Listed™ Game", GameWants: true }, "a game its store lists starts: on, within a quarter of a second");
            pc.Set("OLED", false);
            hdr.ScreensChanged();
            Pass(5);
            Check(pc.Take() == "", "switched off by hand meanwhile: it stays off, also when Windows says that the screens changed");
            pc.Set("OLED", true);
            pc.Running[201] = Exe("Listed", "UnityCrashHandler64.exe");
            pc.Running.Remove(200);
            Pass(4);
            Check(pc.Take() == "" && hdr.Now.Reason.Length > 0, "it ends: not at once");
            Pass(50);
            Check(pc.Take() == "OLED off", "then off, whatever its crash reporter still does");
            pc.Running.Remove(201);

            pc.Running[210] = Exe("Listed", "launcher.exe");
            Pass(3);
            pc.Running.Remove(210);
            Pass(30);
            pc.Running[211] = Exe("Listed");
            Pass(60);
            Check(pc.Take() == "OLED on", "a launcher that ends and starts the game half a minute later: on all the while");
            pc.Running.Remove(211);
            Pass(6);
            Check(pc.Take() == "OLED off", "off soon after a game that ran for a while");

            pc.Steam = 10;
            Pass(0.5);
            Check(pc.Take() == "OLED on", "Steam says it's starting it: on before its program is there");
            Pass(70);
            Check(pc.Take() == "OLED off", "which never comes: off after a minute");
            pc.Steam = 0;
            Pass(1);

            pc.Running[220] = Exe("Plain");
            Pass(5 * 60);
            pc.Running.Remove(220);
            Pass(60);
            Check(without.Count == 0 && pc.Take() == "", "a game that isn't listed: HDR stays off");
            for (int i = 0; i < 2; i++)
            {
                pc.Running[221] = Exe("Plain");
                Pass(11 * 60);
                pc.Running.Remove(221);
                Pass(10);
            }
            Check(without is ["Plain \"Quoted\" Game"], "played for ten minutes without HDR: said once, not again");
            pc.Running[222] = Exe("Plain");
            Pass(1);
            hdr.Choose("steam:20", true);
            Pass(1);
            Check(pc.Take() == "OLED on", "ticked while it runs: on at once");
            hdr.Choose("steam:20", false);
            Pass(1);
            Check(pc.Take() == "OLED off", "and off again");
            pc.Running.Remove(222);
            Pass(60);
            hdr.Choose("steam:10", false);
            pc.Running[223] = Exe("Listed");
            Pass(2);
            Check(pc.Take() == "", "a listed game you've unticked: off, your word counts");
            hdr.ToggleNext();
            Pass(1);
            Check(pc.Take() == "OLED on" && hdr.Now.GameWants, "the tray menu, while it runs: on for this time");
            hdr.ToggleNext();
            Pass(1);
            Check(pc.Take() == "OLED off", "and off with the next click");
            pc.Running.Remove(223);
            Pass(60);
            hdr.Choose("steam:10", true);

            // ---------- the next game, the video ----------
            hdr.ToggleNext();
            Pass(1);
            Check(pc.Take() == "OLED on" && hdr.Now.Next, "HDR for the next game: on before it starts");
            pc.Running[230] = Exe("Plain");
            Pass(20 * 60);
            Check(pc.Take() == "" && !hdr.Now.Next && hdr.Now.GameWants, "stays on for whichever game comes, also an unticked one");
            pc.Running.Remove(230);
            Pass(6);
            Check(pc.Take() == "OLED off" && hdr.Games().Single(g => g.Steam == 20).Choice == false, "off when it has ended; its tick is as it was");
            hdr.ToggleNext();
            Pass(5 * 60 + 1);
            Check(pc.Take() == "OLED on, OLED off", "no game within five minutes: off");
            hdr.ToggleNext();
            pc.Whole = (100, @"C:\Windows\explorer.exe");
            Pass(2);
            pc.Running[231] = @"D:\Old\oldgame.exe";
            pc.Whole = (231, @"D:\Old\oldgame.exe");
            Pass(6 * 60);
            Check(pc.Take() == "OLED on" && hdr.Now.Game is not null && hdr.Games().All(g => g.Exe != @"D:\Old\oldgame.exe"), "a program nobody knows as a game, started since and filling the screen, is the next game; it isn't put on the list");
            pc.Running.Remove(231);
            pc.Whole = null;
            Pass(6);
            Check(pc.Take() == "OLED off", "off when it has ended");

            pc.Running[300] = @"C:\Program Files\Mozilla Firefox\firefox.exe";
            pc.Holders = ["firefox.exe", "chatter.exe"];
            hdr.ToggleVideo();
            Pass(60 * 60);
            Check(pc.Take() == "OLED on" && hdr.Now is { Video: true, Reason: "a video" }, "HDR for this video: on as long as it plays");
            pc.Holders = ["chatter.exe"];
            Pass(5 * 60 + 35);
            Check(pc.Take() == "OLED off" && !hdr.Now.Video, "paused for five minutes: off, though a chat still keeps the display on");
            pc.Holders = ["firefox.exe"];
            hdr.ToggleVideo();
            Pass(60);
            pc.Holders = [];
            Pass(3 * 60);
            pc.Holders = ["firefox.exe"];
            Pass(10 * 60);
            Check(pc.Take() == "OLED on", "paused for three minutes: still on");
            pc.Holders = [];
            Pass(5 * 60 + 35);
            Check(pc.Take() == "OLED off" && !hdr.Now.Video, "paused for five: off");
            hdr.ToggleVideo();
            pc.Holders = ["firefox.exe"];
            Pass(60);
            pc.Running.Remove(300);
            Pass(6);
            Check(pc.Take() == "OLED on, OLED off", "the browser is closed: off at once");
            pc.Holders = [];
            hdr.ToggleVideo();
            Pass(1);
            hdr.ToggleVideo();
            Pass(1);
            Check(pc.Take() == "OLED on, OLED off", "a second click: off");
            hdr.ToggleVideo();
            pc.Holders = null;
            Pass(60 * 60);
            Check(pc.Take() == "OLED on", "without admin rights nobody can tell whether it plays: on until the second click");
            hdr.ToggleVideo();
            Pass(1);
            Check(pc.Take() == "OLED off" && hdr.FirstVideo() && !hdr.FirstVideo(), "which works; the hint about reloading comes once");

            // ---------- when Windows won't ----------
            pc.Refuse = 3;
            pc.Running[240] = Exe("Listed");
            Pass(5);
            Check(pc.Take() == "OLED on", "Windows refuses at first: tried again");
            pc.Refuse = 2;
            pc.Running.Remove(240);
            Pass(70);
            Check(pc.Take() == "OLED off", "also when switching off");
            pc.Refuse = 1000;
            pc.Running[241] = Exe("Listed");
            Pass(12);
            pc.Refuse = 0;
            Pass(60);
            Check(pc.Take() == "" && hdr.Now.Problem == "not now", "refused for ten seconds: given up, not in the middle of the game, and the problem is known");
            pc.Running.Remove(241);
            Pass(60);
            pc.Take();
            pc.Running[242] = null; // Windows doesn't name it yet
            Pass(0.5);
            pc.Running[242] = Exe("Listed");
            Pass(0.5);
            Check(pc.Take() == "OLED on", "a program Windows can't name in its first moment is asked about again");

            // ---------- GearTray ends, or crashes ----------
            hdr.AtExit();
            Check(pc.Take() == "", "GearTray ends in the middle of a game: HDR stays on");
            hdr = New();
            pc.Running.Remove(242);
            Pass(1);
            Check(pc.Take() == "OLED off", "the game ended before GearTray is back: the next start switches it off");
            hdr.ToggleVideo();
            Pass(1);
            pc.Take();
            hdr.AtExit();
            Check(pc.Take() == "OLED off", "it ends during a video: off");
            hdr = New();
            Pass(1);
            pc.Running[243] = Exe("Listed");
            Pass(1);
            pc.Take();
            var all = pc.All.ToList();
            pc.All = [FakePc.Screen("Second", true, null)]; // a screen key: only the other one
            hdr.ScreensChanged();
            pc.Running.Remove(243);
            Pass(60);
            Check(pc.Take() == "", "the screen is off when the game ends: nothing to switch");
            pc.All = all;
            hdr.ScreensChanged();
            Pass(1);
            Check(pc.Take() == "OLED off", "it's back: then");
            pc.All = [FakePc.Screen("Dim", true, true)];
            hdr.ScreensChanged();
            Pass(1);
            Check(pc.Take() == "Dim off" && hdr.Screens() is [{ Name: "OLED", Use: true }, { Name: "Dim", Use: true }], "a screen key brings up another one with HDR on: off on the desktop there too");
            hdr.UseScreen("Dim", false);
            pc.Running[244] = Exe("Listed");
            Pass(40);
            Check(pc.Take() == "" && !hdr.Now.Screen, "that one unticked: left alone, also for a game");
            pc.Set("Dim", true);
            hdr.ScreensChanged();
            pc.Running.Remove(244);
            Pass(60);
            Check(pc.Take() == "", "and if you switch it on there yourself, it stays on");
            pc.All = [.. all.Select(s => s with { Hdr = s.Hdr is null ? null : false })];
            hdr.ScreensChanged();
            Pass(1);

            // ---------- the list ----------
            pc.Running[250] = @"D:\Mystery\mystery.exe";
            pc.Running[251] = @"D:\NeverAGame\steamapps\x.exe";
            Pass(1);
            Check(File.ReadAllText(file).Contains("mystery.exe") && !File.ReadAllText(file).Contains("NeverAGame"), "a game found only by its program goes on the list; what's never a game doesn't");
            pc.Running.Remove(250);
            pc.Running.Remove(251);
            Manifest(steam, 70, "New Game", "New Game");
            pc.Running[252] = Exe("New Game");
            Pass(1);
            Check(hdr.Games().Any(g => g.Key == "steam:70" && g.Name == "New Game"), "one installed since is found when it starts, with its store's name");
            store = "no internet";
            asked = 0;
            hdr.LookUpAsync(today, 0).Wait();
            hdr.LookUpAsync(today, 0).Wait();
            Check(asked == 1 && hdr.LookUpProblem == "no internet", "a store that doesn't answer isn't asked again right away");
            hdr.SetLookUp(false);
            store = null;
            pc.Now += 4_000_000;
            hdr.LookUpAsync(today, 0).Wait();
            Check(asked == 1, "looking up switched off: no store is asked");
            hdr = New();
            Check(hdr.Automatic && !hdr.LookUp && hdr.Games().Single(g => g.Steam == 20).Choice == false && hdr.Games().Single(g => g.Steam == 10).Choice == true, "after a restart everything is as it was");
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                string why = "";
                try { hdr.Choose("steam:20", true); } catch (Exception ex) { why = ex.Message; }
                Check(why.Length > 0 && hdr.Games().Single(g => g.Steam == 20).Choice == false, "a choice that can't be saved is told, and doesn't count");
            }
            File.WriteAllText(file, "{ cut off");
            hdr = New();
            Check(!hdr.Automatic && hdr.Games().Count == 0 && File.Exists(file + ".broken"), "a broken file: off, set aside, and the list starts again");
            pc.All = [FakePc.Screen("Plain", true, null)];
            pc.Running.Clear();
            hdr.Refresh();
            hdr.SetAutomatic(true);
            pc.Running[260] = Exe("Listed");
            hdr.Choose("steam:10", true);
            Pass(20);
            Check(pc.Take() == "" && !hdr.Now.Screen, "a main screen without HDR: nothing is switched");

            // ---------- this PC, only read ----------
            var real = new WindowsPc();
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < 100; i++) real.Processes();
            Console.WriteLine($"  {real.Processes().Count} processes on this PC, listed in {watch.Elapsed.TotalMilliseconds / 100:0.00} ms; {InstalledGames.Scan().Count} games");
            Check(real.PathOf((uint)Environment.ProcessId) == Environment.ProcessPath && real.Processes().Contains((uint)Environment.ProcessId), "this PC's processes can be read");
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (Exception) { } }
        return ok ? 0 : 1;
    }
}
