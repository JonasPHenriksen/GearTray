using GearTray.Util;

namespace GearTray;

/// <summary>The PC tab from the command line: its list, and the offline checks of its changes, "what stands out" and the comparison.</summary>
internal static partial class Cli
{
    /// <summary>--pc: every setting on the PC tab as Windows has it now, and what it was before GearTray changed it. Only reads.</summary>
    private static int PcList()
    {
        // The installed GearTray's notes: everybody on this PC who may read its Data folder can read them.
        string installed = Path.Combine(Elevation.DataDir, "pc-settings.json");
        var pc = new PcSettings(File.Exists(installed) ? installed : Path.Combine(Log.Directory, "pc-settings.json"), _ => { });
        int failed = 0;
        void Show(Func<PcSetting> make)
        {
            try
            {
                var s = make();
                string? now = s.Read(), was = pc.Original(s);
                Console.WriteLine($"  {s.Name}: {(now is null ? "Windows doesn't say" : s.Say(now))}{(was is null ? "" : $" (before GearTray changed it: {s.Say(was)})")}");
            }
            catch (Exception ex) { failed++; Console.WriteLine($"  can't be read: {ex.Message}"); }
        }
        foreach (var screen in Displays.Screens())
        {
            Show(() => new ScreenRate(screen));
            Console.WriteLine($"    {screen.Width}x{screen.Height}{(screen.Main ? ", main" : "")}; it offers {string.Join(", ", screen.Rates)} Hz");
            if (screen.Hdr is not null) Show(() => new ScreenHdr(screen));
        }
        foreach (var make in new Func<PcSetting>[] { () => new MouseAcceleration(), () => new PointerSpeed(), () => new PowerPlan(), PowerTime.ScreenOff, PowerTime.Sleep, () => RegistrySwitch.GameMode, () => RegistrySwitch.BackgroundRecording })
            Show(make);
        foreach (var program in StartupSwitch.List()) Show(() => program);
        Console.WriteLine($"  Hardware-accelerated GPU scheduling: {Displays.GpuScheduling() switch { true => "on", false => "off", _ => "none" }} (only shown)");
        if (PcStats.GpuPowerLimits() is { } l) Console.WriteLine($"  Graphics card power limit: {l.Now:0} W (normally {l.Default:0} W, {l.Min:0}-{l.Max:0} W allowed; only shown)");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>A setting of a made-up Windows. Raw is how that Windows has it: "not there" is off.</summary>
    private sealed class FakeSetting(string id, string raw) : PcSetting(id, id)
    {
        public string? Raw = raw;
        public bool Refuses, Fails;
        public int Writes;
        public override string Snapshot() => Raw ?? throw new InvalidOperationException("no answer");
        public override string? Read() => Raw is null ? null : ValueOf(Raw);
        public override string ValueOf(string snapshot) => snapshot == "not there" ? "off" : snapshot;
        public override void Write(string value) => Restore(value);
        public override void Restore(string snapshot)
        {
            Writes++;
            if (Fails) throw new UnauthorizedAccessException("not allowed");
            if (!Refuses) Raw = snapshot;
        }
    }

    private static int PcTest()
    {
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }
        string dir = Directory.CreateTempSubdirectory("geartray-pc-test-").FullName, file = Path.Combine(dir, "pc-settings.json");
        try
        {
            // changing and putting back
            var notes = new List<string>();
            var pc = new PcSettings(file, notes.Add);
            var s = new FakeSetting("a", "not there");
            Check(pc.Original(s) is null && !File.Exists(file), "nothing changed: nothing to put back, no file");
            pc.Change(s, "off");
            Check(s.Writes == 0 && notes.Count == 0 && !File.Exists(file), "set to what it is: nothing happens");
            pc.Change(s, "on");
            Check(s.Raw == "on" && pc.Original(s) == "off" && notes is ["a: off → on"], "changed: it's written, what it was is known, and it's in the history");
            pc = new PcSettings(file, notes.Add); // GearTray restarted
            pc.Change(s, "other");
            Check(pc.Original(s) == "off" && notes.Count == 2, "changed again, also after a restart: what it was at first stays noted");
            pc.Change(s, "off");
            Check(s.Raw == "not there" && pc.Original(s) is null && !File.ReadAllText(file).Contains("\"a\""), "back by hand or with Put back: exactly as it was, a value that wasn't there is gone again");
            pc.Change(s, "on");
            s.Raw = "off"; // changed in Windows meanwhile
            Check(pc.Original(s) is null, "put back in Windows itself: nothing to put back");
            s.Raw = "third";
            Check(pc.Original(s) == "off", "changed to something else in Windows: it can still be put back");

            string Why(PcSetting x, string value) { try { pc.Change(x, value); return ""; } catch (Exception ex) { return ex.Message; } }
            var refuses = new FakeSetting("b", "1") { Refuses = true };
            var fails = new FakeSetting("c", "1") { Fails = true };
            Check(Why(refuses, "2") == "Windows keeps it at 1" && Why(fails, "2") == "not allowed" && pc.Original(refuses) is null && !File.ReadAllText(file).Contains("\"b\""), "a change Windows doesn't take is told, and leaves nothing noted");
            Check(Why(new FakeSetting("d", "1") { Raw = null }, "2") == "Windows doesn't say what it is now", "a setting that can't be read isn't changed");
            var rate = new FakeSetting("e", "144"); // tried out already: it's on the new value
            pc.Change(rate, "144", was: "59");
            Check(rate.Raw == "144" && pc.Original(rate) == "59" && notes[^1] == "e: 59 → 144", "a refresh rate that was tried first keeps the one from before");
            var before = new FakeSetting("f", "1");
            File.WriteAllText(file, "{ cut off");
            Check(Why(before, "2").Contains("can't be read") && before.Writes == 0, "without the notes of what was, nothing is changed");
            File.WriteAllText(file, """{ "Originals": null, "Rates": null }""");
            Check(Why(before, "2") == "" && before.Raw == "2", "a file with nothing in it works");
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
                Check(Why(new FakeSetting("g", "1"), "2").Length > 0, "nor while the file is held by another program");

            // refresh rates over screen switches
            Displays.ScreenInfo Screen(string name, int hz, params int[] rates) => new(name, name, @"\\.\" + name, 2560, 1440, hz, rates, true, null);
            var now = new List<Displays.ScreenInfo> { Screen("A", 175, 175, 60), Screen("B", 59, 144, 60, 59) };
            var set = new List<string>();
            int refuse = 0;            // how often Windows says no first
            bool screensFail = false;
            IReadOnlyList<Displays.ScreenInfo> Look() => screensFail ? throw new InvalidOperationException("the lock screen is up") : [.. now];
            void SetRate(Displays.ScreenInfo x, int hz, bool save)
            {
                if (refuse-- > 0) throw new InvalidOperationException("not now");
                set.Add($"{x.Name} {hz}{(save ? "" : " for now")}");
                int i = now.FindIndex(y => y.Key == x.Key);
                now[i] = now[i] with { Hz = hz };
            }
            void To(params (string Name, int Hz)[] screens) { now.Clear(); now.AddRange(screens.Select(x => x.Name == "A" ? Screen("A", x.Hz, 175, 60) : Screen(x.Name, x.Hz, 144, 60))); }
            void Switch(params (string Name, int Hz)[] screens) { pc.BeforeSwitch(); To(screens); pc.AfterSwitch(); }
            pc = new PcSettings(file, notes.Add, Look, SetRate);
            Switch(("A", 175), ("B", 60));
            Check(set.Count == 0, "no rate chosen: a switch changes none");
            Check(pc.TryRate("B", 144) == 60 && pc.Trying && set is ["B 144 for now"], "a new rate is tried without saving it");
            pc.KeepTrial();
            Check(!pc.Trying && set[^1] == "B 144" && notes[^1] == "B refresh rate: 60 Hz → 144 Hz", "Keep: saved, and in the history");
            set.Clear();
            Switch(("A", 175)); Switch(("B", 60));
            Check(set is ["B 144"], "Windows brings B up at 60 Hz with other screens: it gets the chosen 144 again");
            set.Clear();
            Switch(("A", 175), ("B", 143));
            Check(set.Count == 0, "143.97 Hz called 143 is the same rate");
            Switch(("A", 60), ("B", 60), ("C", 60));
            Check(set is ["B 144"], "a set of screens Windows changed by itself doesn't count as your choice");
            set.Clear();
            To(("B", 60)); // a monitor switched off: Windows changes the set by itself, and brings B up on its own idea of a rate
            pc.NoticeRates();
            Switch(("A", 175), ("B", 60));
            Check(set is ["B 144"], "nor does one after a monitor was switched off");
            set.Clear();
            now[1] = now[1] with { Hz = 60 };
            pc.NoticeRates();
            Switch(("B", 60));
            Check(set.Count == 0, "set to 60 Hz in Windows while the same screens are on: that counts from then on");
            pc.TryRate("B", 144); pc.KeepTrial();
            set.Clear();
            refuse = 1;
            Switch(("A", 175), ("B", 60));
            Check(set.Count == 0, "Windows refuses after a switch: nothing else breaks");
            Switch(("B", 60));
            Check(set is ["B 144"], "and the choice isn't forgotten: the next switch sets it");
            set.Clear();
            Switch(("A", 175));
            Check(set.Count == 0, "a screen that's off is left alone");

            // a trial that doesn't end with Keep
            To(("A", 175), ("B", 60));
            pc.TryRate("A", 60);
            set.Clear();
            Check(pc.EndTrial() && set is ["A 175 for now"] && !pc.Trying, "no answer: back to the old rate");
            pc.TryRate("A", 60);
            set.Clear();
            refuse = 4;
            Check(pc.EndTrial() && set is ["A 175 for now"], "Windows refuses at first: tried until it works");
            pc.TryRate("A", 60);
            screensFail = true;
            bool ended = pc.EndTrial(attempts: 3);
            screensFail = false;
            Check(!ended && pc.Trying && pc.EndTrial(attempts: 1) && now[0].Hz == 175, "it refuses all the while (the lock screen): not forgotten, tried again later");
            pc.TryRate("A", 60);
            Switch(("A", 175), ("B", 144));
            Check(!pc.Trying && now[0].Hz == 175, "a screen key during the trial: back first, so Windows doesn't remember the tried rate");
            string gone = "";
            try { pc.KeepTrial(); } catch (InvalidOperationException ex) { gone = ex.Message; }
            Check(gone.Contains("went back"), "Keep after that says so");
            pc.TryRate("A", 60);
            To(("B", 144));
            set.Clear();
            Check(pc.EndTrial() && set.Count == 0 && !pc.Trying, "the screen is off by then: nothing to go back to, and no other screen is touched");
            To(("A", 175), ("B", 144));
            refuse = 1;
            bool threw = false;
            try { pc.TryRate("A", 60); } catch (InvalidOperationException) { threw = true; }
            Check(threw && !pc.Trying && now[0].Hz == 175, "a rate Windows won't set: told, nothing on trial");
            pc.TryRate("A", 60);
            File.WriteAllText(file, "{ cut off");
            threw = false;
            try { pc.KeepTrial(); } catch (InvalidOperationException) { threw = true; }
            File.Delete(file);
            Check(threw && !pc.Trying && now[0].Hz == 175, "Keep that can't be noted: back to the old rate, not kept without a way back");

            var (offered, isNow) = Displays.Rates([60, 59, 144, 143, 100], 59);
            Check(offered.SequenceEqual([144, 100, 60]) && isNow == 60 && Displays.Rates([59, 144], 59) is ({ Count: 2 }, 59) && Displays.Rates([], 75) is ({ Count: 1 }, 75), "a rate Windows lists as 59 and 60 is one, whichever it's called");
            var like = new ScreenRate(Screen("A", 60, 60));
            Check(like.Same("59", "60") && !like.Same("60", "75") && !like.Same(null, "60"), "and reading it back as the other one isn't a failure");

            // values as Windows keeps them
            Check(new MouseAcceleration().ValueOf("6,10,1") == "on" && new MouseAcceleration().ValueOf("0,0,0") == "off" && RegistrySwitch.GameMode.ValueOf("not there") == "on"
                  && RegistrySwitch.GameMode.ValueOf("dword 0") == "off" && RegistrySwitch.BackgroundRecording.ValueOf("not there") == "off" && RegistrySwitch.BackgroundRecording.ValueOf("dword 1") == "on",
                "mouse and game settings are read as Windows means them, also when they were never set");
            Check(PowerTime.Time(0) == "never" && PowerTime.Time(900) == "after 15 minutes" && PowerTime.Time(18000) == "after 5 hours" && PowerTime.Time(90) == "after 90 seconds", "times in words");
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (Exception) { } }

        // what stands out
        var today = new DateTime(2026, 12, 23, 20, 0, 0);
        History.EventRow Event(double daysAgo, string kind, string text) => new(today.AddDays(-daysAgo), kind, text);
        Displays.ScreenInfo slow = new("VG27A", "k", @"\\.\DISPLAY2", 1440, 2560, 59, [144, 60, 59], false, false), fast = slow with { Name = "Main", Hz = 175, Rates = [175, 144] }, nearly = slow with { Name = "Nearly", Hz = 60, Rates = [70, 60] };
        StartingProgram discord = new("Run key entry Discord (you)", "Discord", true), off = new("Run key entry Off (you)", "Off", false);
        var found = Findings.Look(today, [fast, nearly], [discord], [], [Event(9, "startup", "Starts by itself now: the Run key entry Discord (you): x.exe")], recording: false);
        Check(found.Count == 0, "all well, and nothing new in the last 7 days: nothing stands out");
        found = Findings.Look(today, [fast, slow], [discord, off], [new("space D:", "D: is nearly full", "D: has 20 GB of 1000 GB free")],
        [
            Event(2, "startup", "Starts by itself now: the Run key entry Discord (you): x.exe"), Event(1, "startup", "Starts by itself now: the Run key entry Off (you): y.exe"),
            Event(1, "startup", @"Starts by itself now: the scheduled task \Updater: z.exe"), Event(3, "busy", "CPU at 95 °C or more for 3 min (up to 96 °C)"),
            Event(2, "busy", "CPU at 95 °C or more for 5 min (up to 98 °C), in Some Game"), Event(1, "busy", "Some Game stuttered: 4 frames over 50 ms in 10 s. Nothing else was busy"),
        ], recording: true);
        foreach (var f in found) Console.WriteLine($"  {f.Text} [{f.Button} {f.Target}]");
        Check(found.Select(f => f.Target).SequenceEqual(["ms-settings:storagesense", "pc.screens", "pc.startup", "pc.hardware"]), "a full disk, a slow screen, a new program that's still on, and heat; each leads to its setting");
        Check(found[1].Text.Contains("59 Hz") && found[1].Text.Contains("144 Hz") && found[2].Text.StartsWith("Discord starts with Windows since 21 December") && found[3].Text.Contains("2 times") && found[3].Text.Contains("98 °C"), "they say what was found");
        var stutter = Enumerable.Range(1, 3).Select(i => Event(i, "busy", "Some Game stuttered: 4 frames over 50 ms in 10 s")).ToList();
        Check(Findings.Look(today, [], [], [], stutter, true) is [{ Target: "pc.games" }] && Findings.Look(today, [], [], [], stutter, false).Count == 0, "stutter counts while background recording is on, not without it");

        // before and after
        History.SessionRow Play(double daysAgo, double minutes, string game, double? fps, double low = 80, double temp = 60, double power = 200) =>
            new(today.AddDays(-daysAgo), today.AddDays(-daysAgo).AddMinutes(minutes), minutes, game, fps, low, 0, "", 70, temp, power);
        List<History.SessionRow> sessions =
        [
            Play(40, 60, "A", 100), Play(39, 30, "A", 130), Play(38, 5, "A", 999), Play(37, 60, "B", 60), Play(36, 60, "A", null),
            Play(20, 60, "A", 140, 100, 66, 250), Play(19, 60, "A", 160, 110, 68, 270), Play(18, 60, "B", 60), Play(3, 60, "A", 150), Play(2, 60, "A", 150),
        ];
        Check(Findings.Compare([Event(30, "setting", "Windows' Game Mode: on → off"), Event(29.99, "setting", "Windows' Game Mode: off → on")], sessions).Count == 0
              && Findings.Compare([Event(30, "setting", "Power plan: A → B"), Event(29.99, "setting", "Power plan: B → C")], sessions) is [{ Change: "Power plan: A → C" }], "switched on and off again isn't a change; two steps are one");
        Check(Findings.Compare([Event(19.5, "change", "GPU driver: 1 → 2")], [Play(30, 60, "A", 100), Play(29, 60, "A", 100), Play(20, 60, "A", 200), Play(10, 60, "A", 150), Play(9, 60, "A", 150)]) is [{ Before.Fps: 100, After.Fps: 150 }],
            "the day before a new driver was noticed is neither before nor after");
        History.EventRow[] settings = [Event(30, "setting", "Power plan: Balanced → High performance"), Event(29.99, "setting", "Background recording: on → off"), Event(28, "setting", "Pointer speed: 10 → 9"), Event(10, "change", "GPU driver: 1 → 2"), Event(9, "change", "Memory: 32 GB → 64 GB")];
        var compared = Findings.Compare(settings, sessions);
        foreach (var c in compared) Console.WriteLine($"  {c.Time:d MMM} {c.Change}: {c.Game} {c.Before.Fps:0} → {c.After.Fps:0}");
        Check(compared.Count == 2 && compared[0].Change == "GPU driver: 1 → 2" && compared[1].Change == "Power plan: Balanced → High performance; Background recording: on → off", "the newest first; two changes with no game between them are one; mouse settings and other hardware don't count");
        Check(compared[1] is { Game: "A", Before: { Sessions: 2, Fps: 110 }, After: { Sessions: 2, Fps: 150, Low: 105, GpuTemp: 67, GpuPower: 260 } }, "averages count by length; short sessions, ones without a frame rate, and games with too few are left out");
        Check(compared[0].Before.Sessions == 2 && compared[0].After.Sessions == 2, "each side ends at the next change");
        Check(Findings.Compare([], sessions).Count == 0 && Findings.Compare(settings, []).Count == 0, "nothing to compare: an empty list");

        // where a notification leads
        Check(History.Target("startup", "Run key entry Discord (you): x.exe") == "pc.startup" && History.Target("startup", @"scheduled task \X: y.exe") == "insights" && History.Target("problems", "Run key entry") == "insights" && History.Target("startup", "Run key entry X (you, once): y.exe") == "insights" && History.Target("startup", "startup folder item the startup folder itself is elsewhere (another account): D:\\x") == "insights",
            "a notification about a program that can be switched off leads to its switch, any other to Insights");

        // this PC's own, only read
        Check(StartupSwitch.List().All(p => p.Read() is "on" or "off"), "this PC's startup programs can be read");
        try { Console.WriteLine($"  {Displays.Screens().Count} screens on this PC"); }
        catch (InvalidOperationException ex) { Console.WriteLine($"  Skipped: Windows doesn't say which screens are on now ({ex.Message})"); } // the lock screen, a remote session
        return ok ? 0 : 1;
    }
}
