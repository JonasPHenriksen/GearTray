using GearTray.Devices;
using GearTray.Util;

namespace GearTray;

/// <summary>More of the offline checks (see SelfTests in Cli.cs): the sound output, backups and updates.</summary>
internal static partial class Cli
{
    /// <summary>
    /// Sound follows the headset: when it counts as turned on or off, and which output goes where. Then the outputs this PC
    /// has. live: also sets each default output to what it is already, to see whether Windows still takes that.
    /// </summary>
    private static int SoundTest(bool live)
    {
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }

        var p = new HeadsetPresence(null);
        Check(p.Seen(false, 0) is null && p.Seen(false, 60_000) is null && p.Last == false, "never seen before: only noted");
        Check(p.Seen(true, 63_000) == true && p.Seen(true, 66_000) is null, "turned on: at once, and only once");
        Check(p.Seen(false, 70_000) is null && p.Seen(false, 76_000) is null && p.Seen(true, 78_000) is null && p.Last == true, "off for 8 seconds (a battery swap): nothing");
        Check(p.Seen(false, 90_000) is null && p.Seen(false, 99_999) is null && p.Seen(false, 100_000) == false && p.Seen(false, 103_000) is null, "off for 10 seconds: turned off, once");
        p = new HeadsetPresence(true);
        Check(p.Seen(false, 0) is null && p.Seen(false, 12_000) == false, "on when GearTray last saw it and off at the next start: turned off");
        p = new HeadsetPresence(true);
        Check(p.Seen(true, 0) is null, "still on at the next start: nothing");

        SoundOutput headset = new("{1}", "Headphones (Arctis)"), monitor = new("{2}", "Monitor"), other = new("{3}", "Speakers");
        SoundOutput[] all = [headset, monitor, other];
        var s = new HeadsetSoundSettings { OnId = "{1}", OnName = headset.Name, OffId = "{2}", OffName = monitor.Name };
        Check(HeadsetSound.Route(all, s, headsetOn: true) == (monitor, headset) && HeadsetSound.Route(all, s, headsetOn: false) == (headset, monitor), "on: from the monitor to the headset; off: back");
        Check(HeadsetSound.Route([headset with { Id = "{9}" }, monitor], s, true).To?.Id == "{9}", "an output that got a new id is found by its name");
        Check(HeadsetSound.Route([headset, other], s, false).To is null, "an output that isn't there: nowhere to go");
        s.OffId = "{1}";
        Check(HeadsetSound.Route(all, s, true) == (null, null) && HeadsetSound.Route(all, new(), true) == (null, null), "the same output twice, or none chosen: nothing");

        List<SoundOutput> here;
        try { here = SoundOutputs.List(); }
        catch (Exception ex) { Check(false, "this PC's outputs are listed: " + ex.Message); return 1; }
        string? now = SoundOutputs.Default(CoreAudio.Multimedia);
        foreach (var o in here) Console.WriteLine($"  {(o.Id == now ? "* " : "  ")}{o.Name}");
        Check(here.All(o => o.Id.Length > 0 && o.Name.Length > 0) && (now is null || here.Any(o => o.Id == now)), $"this PC's {here.Count} outputs have names, and the default is one of them");
        if (live)
            foreach (int role in new[] { CoreAudio.Console, CoreAudio.Multimedia, CoreAudio.Communications })
                if (SoundOutputs.Default(role) is { } id)
                {
                    SoundOutputs.SetDefault(id, role);
                    Check(SoundOutputs.Default(role) == id, $"Windows takes a default output from GearTray (kind {role}, set to what it was)");
                }
        return ok ? 0 : 1;
    }

    // ---------- backups ----------

    /// <summary>A made-up mouse with five profiles, which forgets an unsaved profile switch at a power cycle as the real one does.</summary>
    private sealed class FakeMouse : IMouseStore
    {
        private readonly MouseSettings[] _settings = [.. Enumerable.Range(0, 5).Select(i => new MouseSettings
        {
            ActiveStage = 1, Dpi = [400 + 100 * i, 800, 1600, 3200], DpiColors = [Color.Red, Color.Lime, Color.Blue, Color.White], PollingHz = 1000, DebounceMs = 12,
            SleepMinutes = 5, LowBatteryWarning = 20,
        })];
        private readonly MouseAction[][] _buttons = [.. Enumerable.Range(0, 5).Select(_ => RogOmniMouse.ButtonSlots.Select(s => MouseAction.Find(s.SourceCode, 1)).ToArray())];
        private readonly MouseLighting[] _light = [.. Enumerable.Repeat(new MouseLighting(MouseLightMode.Static, Color.FromArgb(255, 0, 0), 50), 5)];
        private int _now = 2;
        public int StartsWith = 2, Writes, AsleepAfter = int.MaxValue, LosesSwitches;
        public bool Booster { get; set; }
        public string Name { get; set; } = "Test mouse";
        public (int Min, int Max) DpiRange => (50, 36000);
        public bool HasLighting => true;
        private void Awake() { if (AsleepAfter-- <= 0) throw new MouseAsleepException(); }
        public int GetProfile() { Awake(); return _now; }
        public void SwitchProfile(int n) { Awake(); if (LosesSwitches-- > 0) return; _now = n; }
        public void SwitchProfileAndSave(int n) { Awake(); _now = StartsWith = n; Writes++; }
        public bool Halting;
        public MouseSettings ReadSettings() { Awake(); var s = _settings[_now - 1].Clone(); s.Complete = !Halting; return s; }
        public void ApplySettings(MouseSettings want, MouseSettings have) { Awake(); if (Booster && want.PollingHz != have.PollingHz) throw new NotSupportedException(); _settings[_now - 1] = want.Clone(); StartsWith = _now; Writes++; }
        public MouseAction[] ReadButtons() { Awake(); return [.. _buttons[_now - 1]]; }
        public void WriteButtons(IReadOnlyDictionary<int, MouseAction> changes) { Awake(); foreach (var (i, a) in changes) _buttons[_now - 1][i] = a; StartsWith = _now; Writes++; }
        public MouseLighting ReadCurrentLighting() { Awake(); return _light[_now - 1]; }
        public void ApplyLighting(MouseLighting l, bool persist) { Awake(); _light[_now - 1] = l; StartsWith = _now; Writes++; }
        public int Now => _now;
        public MouseSettings this[int profile] => _settings[profile - 1];
        public MouseAction[] Buttons(int profile) => _buttons[profile - 1];
        public MouseLighting[] Light => _light;
    }

    /// <summary>A made-up base station, which tells the bands of the preset in use only.</summary>
    private sealed class FakeHeadset : IHeadsetStore
    {
        public HeadsetState State = new() { EqPreset = 4, EqBandsDb = [1, 2, 3, 0, 0, 0, 0, -1, -2, 5], Complete = true, TransparencyLevel = 5, MicLedBrightness = 5, MicVolume = 7, OledBrightness = 4, VolumePercent = 40, StreamMain = 100 };
        public double[] Custom = [1, 2, 3, 0, 0, 0, 0, -1, -2, 5];
        public int Saves;
        public HeadsetState ReadState() { var s = State.Clone(); s.EqBandsDb = s.EqPreset == 4 ? [.. Custom] : new double[10]; return s; }
        /// <summary>What a power cut would leave: the preset, sidetone and custom EQ as last saved. As the real one, it saves only when something was written.</summary>
        public (int Preset, int Sidetone, double[] Custom) Saved = (4, 0, [1, 2, 3, 0, 0, 0, 0, -1, -2, 5]);
        public void ApplyState(HeadsetState want, HeadsetState have, bool save = true)
        {
            bool eq = want.EqPreset == 4 && (have.EqPreset != 4 || !want.EqBandsDb.SequenceEqual(have.EqBandsDb));
            string Rest(HeadsetState s) { var c = s.Clone(); c.EqBandsDb = []; return System.Text.Json.JsonSerializer.Serialize(c); }
            if (!eq && Rest(want) == Rest(have)) return;
            if (eq) Custom = [.. want.EqBandsDb];
            State = want.Clone();
            if (save) { Saves++; Saved = (State.EqPreset, State.Sidetone, [.. Custom]); }
        }
    }

    /// <summary>Backups on a made-up mouse, headset and folder: nothing here touches the real ones.</summary>
    private static int BackupTest()
    {
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }
        string dir = Directory.CreateTempSubdirectory("geartray-backup-test-").FullName;
        try
        {
            // reading
            var mouse = new FakeMouse();
            var headset = new FakeHeadset();
            var one = MouseBackup.Read(mouse, all: false, default);
            Check(one.Profiles.Keys.SequenceEqual([2]) && mouse.Now == 2 && mouse.Writes == 0, "the profile in use is read without switching");
            var all = MouseBackup.Read(mouse, all: true, default);
            Check(all.Profiles.Count == 5 && all.Profiles[1].Dpi[0] == 400 && all.Profiles[5].Dpi[0] == 800 && mouse.Now == 2 && mouse.StartsWith == 2 && mouse.Writes == 0,
                "all five are read, the mouse ends on its own profile, and nothing is saved in it");
            Check(MouseBackup.Read(mouse, false, new(true, null)).Profiles[2].Light is null
                  && MouseBackup.Read(mouse, false, new(true, new MouseLightingSettings { Mode = MouseLightMode.Rainbow, Color = "#010203", Brightness = 9 })).Profiles[2].Light is { Mode: MouseLightMode.Rainbow },
                "a light GearTray put there isn't taken for the mouse's own");
            mouse.AsleepAfter = 9; // in the middle of the third profile
            bool asleep = false;
            try { MouseBackup.Read(mouse, true, default); } catch (MouseAsleepException) { asleep = true; }
            mouse.AsleepAfter = int.MaxValue;
            Check(asleep && mouse.Now != 2, "a mouse that falls asleep meanwhile says so, and is on another profile then");
            Check(MouseBackup.Read(mouse, true, default, home: 2).Profiles[2].Dpi[0] == 500 && mouse.Now == 2, "the next reading, told which one is its own, brings it back");
            mouse.LosesSwitches = 1;
            all = MouseBackup.Read(mouse, true, default);
            Check(all.Profiles[1].Dpi[0] == 400 && all.Profiles[3].Dpi[0] == 600 && mouse.Now == 2, "a switch that gets lost is sent again");
            mouse.LosesSwitches = 1000;
            bool stuck = false;
            try { MouseBackup.Read(mouse, true, default); } catch (InvalidOperationException) { stuck = true; }
            mouse.LosesSwitches = 0;
            Check(stuck, "a mouse that doesn't switch at all: no profile is taken for another");
            mouse.Halting = true;
            bool halting = false;
            try { MouseBackup.Read(mouse, false, default); } catch (TimeoutException) { halting = true; }
            mouse.Halting = false;
            headset.State.Complete = false;
            try { HeadsetBackup.Read(headset, null); halting = false; } catch (TimeoutException) { }
            headset.State.Complete = true;
            Check(halting, "a reading with parts missing isn't a backup");
            mouse[2].Dpi[0] = 450;
            var merged = MouseBackup.Read(mouse, false, default).Over(all);
            Check(merged.Profiles.Count == 5 && merged.Profiles[2].Dpi[0] == 450 && merged.Profiles[4].Dpi[0] == 700, "a reading of one profile keeps what was known of the others");
            mouse.Name = "Other mouse";
            Check(MouseBackup.Read(mouse, false, default).Over(all).Profiles.Count == 1, "but not of another mouse");
            mouse.Name = "Test mouse";
            mouse[2].Dpi[0] = 500;

            // keeping copies
            var settings = new AppSettings { LowBatteryPercent = 22 };
            settings.KeyboardFeatures.Macros.Add(new Input.Macro { Name = "M", TriggerVk = 0x70, Text = "hello" });
            var devices = new DeviceBackup { Mouse = all, Headset = HeadsetBackup.Read(headset, null) };
            string first = Path.Combine(dir, "copies"), second = Path.Combine(dir, "second");
            var clock = new DateTime(2027, 1, 20);
            var backups = new Backups(first, () => clock);
            var t = new DateTime(2026, 12, 23, 14, 0, 0);
            string? made = backups.Save(settings, devices, t);
            Check(made is not null && Path.GetFileName(made) == "GearTray 2026-12-23 14.00.00.json" && backups.List() is [{ } only] && only.Made == t, "a copy is made, with its time in its name");
            settings.HeadsetSound.WasOn = true;
            settings.LightsOff = true;
            settings.Backup.LastCopied = t;
            devices.Headset!.Noise = NoiseMode.Transparency;
            devices.Mouse!.Profiles[2].Stage = 3;
            devices.Mouse.Profiles[2].ReadAt = t.AddDays(1);
            Check(backups.Save(settings, devices, t.AddMinutes(1)) is null, "GearTray's own notes, noise control and the DPI button are no reason for a new copy");
            settings.LowBatteryPercent = 23;
            Check(backups.Save(settings, devices, t.AddMinutes(2)) is not null && backups.Save(settings, devices, t.AddMinutes(3)) is null, "a changed setting is, once");
            devices.Mouse.Profiles[4].Dpi[0] = 750;
            Check(backups.Save(settings, devices, t.AddMinutes(4)) is not null && backups.List().Count == 3, "and a changed DPI");

            var (back, backDevices, fixes) = Backups.Read(backups.List()[0].Path);
            Check(back.LowBatteryPercent == 23 && back.LightsOff && back.KeyboardFeatures.Macros is [{ Text: "hello" }] && fixes.Count == 0
                  && backDevices is { Mouse.Profiles.Count: 5, Headset.CustomEq.Count: 10 } && backDevices.Mouse.Profiles[4].Dpi[0] == 750 && backDevices.Headset.Noise == NoiseMode.Transparency,
                "a copy reads back whole");
            Check(SettingsStore.Import<AppSettings>(backups.List()[0].Path).LowBatteryPercent == 23, "an older GearTray can import it as a settings file");
            Check(Backups.Changes(new AppSettings(), back) is { Count: > 0 } c && c.Contains("LowBatteryPercent: 15 → 23") && c.All(l => !l.Contains("WasOn")) && Backups.Changes(back, back).Count == 0, "what would change is listed");

            // the second folder
            string Why() { try { backups.CopyTo(second); return ""; } catch (Exception ex) { return ex.GetType().Name; } }
            Check(Why() == "DirectoryNotFoundException" && !Directory.Exists(second), "a second folder that isn't there isn't made");
            Directory.CreateDirectory(second);
            File.WriteAllText(Path.Combine(second, "GearTray notes.json"), "mine");
            Check(Why() == "" && Directory.GetFiles(second).Length == 2 && Why() == "" && Directory.GetFiles(second).Length == 2, "it gets the newest copy, once");
            for (int i = 0; i < 25; i++)
            {
                settings.LowBatteryPercent = 5 + i;
                backups.Save(settings, devices, t.AddHours(1 + i));
                backups.CopyTo(second);
            }
            Check(backups.List().Count == Backups.Keep && backups.List()[0].Made == t.AddHours(25) && Directory.GetFiles(second).Length == Backups.Keep + 1
                  && File.ReadAllText(Path.Combine(second, "GearTray notes.json")) == "mine", $"{Backups.Keep} copies are kept in both, and other files are left alone");
            // one evening of many changes, after days with one each
            string third = Path.Combine(dir, "third");
            var days = new Backups(third, () => clock);
            for (int i = 0; i < 12; i++) { settings.LowBatteryPercent = 10 + i; days.Save(settings, devices, t.AddDays(i)); }
            for (int i = 0; i < 30; i++) { settings.LowBatteryPercent = 10 + i; days.Save(settings, devices, t.AddDays(12).AddMinutes(i)); }
            var left = days.List();
            Check(left.Count == Backups.Keep && left.Select(c => c.Made.Date).Distinct().Count() == Backups.KeepDays && left[0].Made == t.AddDays(12).AddMinutes(29) && left[^1].Made == t.AddDays(3),
                $"an evening of changes leaves the newest copy of each of the {Backups.KeepDays} last days");
            clock = t.AddDays(12).AddMinutes(10); // the clock was ahead, and is right again
            settings.LowBatteryPercent = 44;
            Check(days.List()[0].Made == t.AddDays(11) && days.Save(settings, devices, clock) is not null && days.List()[0].Made == clock && days.Save(settings, devices, clock) is null,
                "copies from the future aren't the newest");
            clock = new DateTime(2027, 1, 20);
            Check(Backups.KnowsFolder(backups.List()[0].Path), "a copy says which second folder it knows");
            File.WriteAllText(backups.List()[0].Path, "{ cut off");
            Check(backups.Save(settings, devices, t.AddDays(3)) is not null, "a damaged newest copy: a new one is made");

            // files that aren't as they should be
            string file = Path.Combine(dir, "file.json");
            SettingsStore.Export(settings, file);
            Check(Backups.Read(file) is { Devices: null, Fixes.Count: 0 }, "an export from before the backups has nothing for the devices");
            File.WriteAllText(file, """{ "LowBatteryPercent": 30, "Devices": "nonsense" }""");
            Check(!Backups.KnowsFolder(file) && Backups.Read(file) is { Devices: null, Settings.LowBatteryPercent: 30, Fixes.Count: 1 }, "a devices part that can't be read is left out, the settings are still taken");
            File.WriteAllText(file, """
                { "LowBatteryPercent": 30, "Devices": { "Headset": { "EqPreset": 99, "CustomEq": null, "Noise": 7 },
                  "Mouse": { "Model": "Test mouse", "Profiles": { "1": null, "9": { "Dpi": [800] }, "2": { "Dpi": [800, 25, 1600, 99999], "DpiColors": ["zz", "00FF00"], "Stage": 7, "PollingHz": 333,
                    "DebounceMs": 1, "AngleTuning": 500, "SleepMinutes": 77, "LowBatteryWarning": 33, "Acceleration": -4, "Light": { "Mode": "Static", "Color": "nope", "Brightness": 500 },
                    "Buttons": [ { "Button": "Wheel click", "Code": 153, "Type": 7 }, { "Button": "Left button", "Code": 229, "Type": 1 }, { "Button": "Back (side)", "Code": 244, "Type": 0 }, null ] } } } } }
                """);
            var (_, wild, wildFixes) = Backups.Read(file);
            Check(wild is { Headset: { EqPreset: 18, Noise: NoiseMode.Off, CustomEq.Count: 0 }, Mouse.Profiles.Count: 2 } && wildFixes.Count > 0 && wildFixes.All(f => f.Setting.StartsWith("Devices.")), "impossible values are put right");
            var skipped = new List<string>();
            var untouched = mouse[2].Clone();
            wild!.Mouse!.Restore(mouse, keepLight: true, skipped);
            foreach (string s in skipped) Console.WriteLine("  " + s);
            Check(mouse[2].Dpi.SequenceEqual(untouched.Dpi) && mouse[2].PollingHz == 1000 && mouse[2].DebounceMs == 12 && mouse[2].SleepMinutes == 5 && mouse[2].LowBatteryWarning == 20 && mouse[2].AngleTuning == 0,
                "what the mouse can't do is left as it was");
            Check(mouse.Buttons(2)[0].Name == "Left click" && mouse.Buttons(2)[2].Name.StartsWith("Middle click") && mouse.Buttons(2)[3].Name == "Mute"
                  && skipped.Any(s => s.Contains("Wheel click does something GearTray doesn't know")) && skipped.Any(s => s.StartsWith("Profile 9")), "a button action GearTray doesn't know is skipped and named; the left button never changes");

            // putting back
            mouse = new FakeMouse();
            var good = MouseBackup.Read(mouse, true, default);
            good.Restore(mouse, false, skipped = []);
            Check(mouse.Writes == 0 && mouse.StartsWith == 2 && mouse.Now == 2 && skipped.Count == 0, "nothing different: nothing is written to the mouse");
            mouse[1].Dpi[1] = 850; mouse[4].PollingHz = 500; mouse[5].DpiColors[0] = Color.Pink; mouse.Buttons(3)[4] = MouseAction.Find(0x68, 0);
            mouse.Light[0] = new(MouseLightMode.Off, Color.Black, 0);
            mouse.Light[1] = new(MouseLightMode.Off, Color.Black, 0);
            var diff = MouseBackup.Changes(MouseBackup.Read(mouse, true, default), good);
            foreach (string s in diff) Console.WriteLine("  " + s);
            Check(diff.Count == 6 && diff[0] == "Profile 1: DPI: 400, 850, 1600, 3200 → 400, 800, 1600, 3200" && diff.Any(d => d == "Profile 3: Forward (side): Key F13 (use as a macro trigger) → Forward"), "what would change is listed");
            good.Restore(mouse, keepLight: true, skipped);
            diff = MouseBackup.Changes(MouseBackup.Read(mouse, true, default), good);
            Check(diff is ["Profile 2: lighting: off → Static #FF0000 50%"] && mouse.StartsWith == 2 && mouse.Now == 2 && skipped.Count == 0, "everything is back, the mouse starts with the profile it had, and GearTray's own light stays");
            bool all5 = true;
            for (int after = 1; after < 60; after++)
            {
                mouse = new FakeMouse { AsleepAfter = after };
                mouse[1].Dpi[1] = 850; mouse[3].Dpi[1] = 850; mouse[5].Dpi[1] = 850;
                try { good.Restore(mouse, true, []); } catch (MouseAsleepException) { }
                mouse.AsleepAfter = int.MaxValue;
                good.Restore(mouse, true, [], home: 2);
                all5 &= mouse[1].Dpi[1] == 800 && mouse[3].Dpi[1] == 800 && mouse[5].Dpi[1] == 800 && mouse.Now == 2 && mouse.StartsWith == 2;
            }
            Check(all5, "a mouse that falls asleep at any moment of it can be put back again, and starts with its own profile");
            mouse = new FakeMouse { Booster = true };
            mouse[1].PollingHz = 500; mouse[1].Dpi[1] = 850;
            good.Restore(mouse, true, skipped = []);
            Check(mouse[1].Dpi[1] == 800 && mouse[1].PollingHz == 500 && skipped is [var why] && why.Contains("Polling Rate Booster"), "with the Polling Rate Booster only the rate is left as it is");
            mouse.Name = "Other mouse";
            bool refused = false;
            try { good.Restore(mouse, true, skipped); } catch (InvalidOperationException) { refused = true; }
            Check(refused, "another mouse doesn't get this one's settings");

            var kept = HeadsetBackup.Read(headset, null);
            headset.State.EqPreset = 2; headset.State.Sidetone = 3; headset.State.VolumePercent = 80; headset.Custom = new double[10];
            var later = HeadsetBackup.Read(headset, kept);
            Check(later.EqPreset == 2 && later.CustomEq.SequenceEqual(kept.CustomEq), "another EQ preset in use: the custom one is remembered");
            Check(HeadsetBackup.Changes(later, kept).Count == 2, "what would change on the headset is listed");
            later.Restore(headset, known: null);
            Check(headset.State.EqPreset == 2 && headset.Custom.SequenceEqual(kept.CustomEq) && headset.Saves == 1, "the custom EQ goes back too while another preset is in use, saved once");
            kept.Restore(headset, known: kept.CustomEq);
            Check(headset.State is { EqPreset: 4, Sidetone: 0, VolumePercent: 80 } && headset.Custom.SequenceEqual(kept.CustomEq), "the headset is back as it was, its volume stays");
            headset.Custom = [9, 9, 9, 9, 9, 9, 9, 9, 9, 9];
            headset.Saves = 0;
            kept.Restore(headset, known: null);
            Check(headset.Saves == 1 && headset.Saved.Custom.SequenceEqual(kept.CustomEq) && headset.Saved.Preset == 4, "only the custom EQ differs: it's saved too");
            headset.Saves = 0;
            kept.Restore(headset, known: null);
            Check(headset.Saves == 0, "nothing different: nothing is written to the base station");

            // writing with normal rights (without admin rights that's simply writing)
            string mine = Path.Combine(dir, "mine.txt");
            AsUser.Run(() => File.WriteAllText(mine, "x"));
            Check(File.Exists(mine), "a write with the user's normal rights");
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (Exception) { } }
        return ok ? 0 : 1;
    }

    // ---------- updates ----------

    /// <summary>Which .NET counts as newer, and answers that aren't Microsoft's list. ask: also asks Microsoft now.</summary>
    private static int UpdateTest(bool ask)
    {
        bool ok = true;
        void Check(bool cond, string what) { Console.WriteLine($"{(cond ? "PASS" : "FAIL")}: {what}"); ok &= cond; }
        var inside = new Version(10, 0, 16);
        Check(DotnetUpdate.IsNewer("10.0.17", inside) && !DotnetUpdate.IsNewer("10.0.16", inside) && !DotnetUpdate.IsNewer("10.0.9", inside), "10.0.17 is newer than 10.0.16, 10.0.16 and 10.0.9 aren't");
        Check(!DotnetUpdate.IsNewer("", inside) && !DotnetUpdate.IsNewer("newest", inside), "no version isn't newer");
        string List(string entries) => "{ \"releases-index\": [" + entries + "] }";
        const string eleven = """{ "channel-version": "11.0", "latest-runtime": "11.0.2", "security": false }""";
        const string ten = """{ "channel-version": "10.0", "latest-runtime": "10.0.17", "latest-release-date": "2027-01-12", "security": true, "eol-date": "2028-11-14" }""";
        var answer = DotnetUpdate.Parse("\uFEFF" + List(eleven + "," + ten), inside);
        Check(answer == new DotnetUpdate.Answer("10.0.17", true, new DateTime(2027, 1, 12), new DateTime(2028, 11, 14)), "the entry for .NET 10 is read, not a newer line's");
        Check(DotnetUpdate.Parse(List("""{ "channel-version": "10.0", "latest-runtime": "10.0.17" }"""), inside) is { Security: false, Released: null, SupportEnds: null }, "dates that are missing are left out");
        string Refused(string json) { try { DotnetUpdate.Parse(json, inside); return "taken"; } catch (InvalidDataException) { return "refused"; } }
        foreach (var (json, what) in new[]
        {
            ("<html>sign in to the hotel's wifi</html>", "a web page"), ("[]", "another list"), ("{}", "an empty answer"), (List(eleven), "a list without .NET 10"), ("null", "null"),
            (List("""{ "channel-version": "10.0", "latest-runtime": "10.0.17; calc.exe" }"""), "a version that isn't one"), (List("""{ "channel-version": "10.0", "latest-runtime": 10 }"""), "a number for a version"),
            (List("""{ "channel-version": "10.0", "latest-runtime": "99.0.1" }"""), "another line's version"), ("{ \"releases-index\": 5 }", "a number for the list"),
        })
            Check(Refused(json) == "refused", $"{what} is refused");
        var now = new DateTime(2026, 12, 23, 12, 0, 0);
        Check(DotnetUpdate.AskedLately(now.AddHours(-23), now) && !DotnetUpdate.AskedLately(now.AddHours(-25), now) && !DotnetUpdate.AskedLately(null, now) && !DotnetUpdate.AskedLately(now.AddDays(9), now),
            "asked once a day, also after a clock that was ahead");
        string dir = Directory.CreateTempSubdirectory("geartray-update-test-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "GearTray"));
            string exe = Path.Combine(dir, "publish", "GearTray.exe");
            Check(Elevation.SourceOf(exe) is null, "a folder without the source isn't where GearTray was built");
            File.WriteAllText(Path.Combine(dir, "update.bat"), "");
            File.WriteAllText(Path.Combine(dir, "GearTray", "GearTray.csproj"), "");
            Check(Elevation.SourceOf(exe) == dir && Elevation.SourceOf(Path.Combine(dir, "GearTray.exe")) is null && Elevation.SourceOf(@"C:\GearTray.exe") is null, "the folder above publish is, when it has the source");
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (Exception) { } }
        // Firmware: ASUS's list, and what counts as news.
        string File_(string version, string release, string title = "", string date = "2026/09/21") => $$"""{ "Version": "{{version}}", "Title": "{{title}}", "ReleaseDate": "{{date}}", "IsRelease": "{{release}}" }""";
        string Asus(string group, params string[] files) => $$"""{ "Result": { "Count": 1, "Obj": [{ "Name": "BIOS Utilities", "Files": [{{File_("9999", "1")}}] }, { "Name": "{{group}}", "Files": [{{string.Join(",", files)}}] }] }, "Status": "SUCCESS" }""";
        const string fail = """{ "Result": null, "Status": "FAIL", "Message": "FAIL" }""";
        Check(FirmwareCheck.Parse(Asus("BIOS", File_("4016", "0", date: "2026/12/10"), File_("3886", "0"), File_("3881", "1"), File_("4004", "1")), null) == new FirmwareCheck.Package("4004", new DateTime(2026, 9, 21)),
            "the newest finished BIOS counts, not a beta or another tool, whatever the order");
        const string harpe = "ROG HARPE ACE AIM LAB EDITION";
        Check(FirmwareCheck.Parse(Asus("Firmware", File_("1.0.0.3", "1", "ROG Polling Rate Booster -Firmware Update Tool"), File_("1.0.0.9", "1", harpe + " FW update"), File_("1.0.0.11", "1", harpe + " FW update", "soon")), harpe)
              == new FirmwareCheck.Package("1.0.0.11", null), "the mouse's own firmware, not the booster's; 11 is newer than 9; a date that isn't one is left out");
        Check(FirmwareCheck.Parse(fail, null) is null && FirmwareCheck.Parse(Asus("BIOS", File_("4016", "0"), File_("40 16", "1"), File_("4017<br>", "1")), null) is null, "a board ASUS doesn't list, or only betas and odd versions: none");
        string RefusedAsus(string json) { try { FirmwareCheck.Parse(json, null); return "taken"; } catch (InvalidDataException) { return "refused"; } }
        Check(new[] { "<html>wifi</html>", "[]", "{}", "null", "{ \"Result\": 5 }", "{ \"Result\": null }", "{ \"Result\": { \"Obj\": 1 } }" }.All(j => RefusedAsus(j) == "refused"), "answers that aren't ASUS's list are refused");
        Check(FirmwareCheck.Asus("ASUSTeK COMPUTER INC.", "TUF GAMING B650-PLUS WIFI", "4004") == ("TUF GAMING B650-PLUS WIFI", "4004") && FirmwareCheck.Asus("Gigabyte", "B650", "F1") is null
              && FirmwareCheck.Asus("ASUSTeK COMPUTER INC.", "X&model=Y", "4004") is null && FirmwareCheck.Asus("ASUS", "G814JI", "G814JI.331") is null && FirmwareCheck.Asus(null, null, null) is null, "only ASUS boards with a plain name and version are asked about");
        FirmwareNote bios = new(), mouse = new();
        FirmwareCheck.Package Of(string v) => new(v, null);
        Check(!FirmwareCheck.Take(bios, "B650", Of("4004"), "4004", now) && bios.Noticed is null && FirmwareCheck.Take(bios, "B650", Of("4020"), "4004", now) && !FirmwareCheck.Take(bios, "B650", Of("4020"), "4004", now.AddDays(7)) && bios.Noticed == now,
            "a newer BIOS is told once");
        var set = new FirmwareSettings { Motherboard = bios, Mouse = mouse };
        Check(FirmwareCheck.News(set, "4004", now.AddDays(1)) is [{ Target: "general.firmware" }] && FirmwareCheck.News(set, "4020", now.AddDays(1)).Count == 0 && FirmwareCheck.News(set, "4004", now.AddDays(31)).Count == 0, "and stands at the top of Insights until it's installed, a month at most");
        Check(FirmwareCheck.Take(bios, "B650", Of("4030"), "4004", now.AddDays(8)) && !FirmwareCheck.Take(bios, "B650", Of("4030"), "4030", now.AddDays(9)) && bios.Noticed is null && !FirmwareCheck.Take(bios, "B650", Of("4030"), "4041", now), "the next one is told again; once installed, or with a beta that's newer, there's nothing to tell");
        Check(!FirmwareCheck.Take(mouse, "Harpe", Of("1.0.0.11"), null, now) && !FirmwareCheck.Take(mouse, "Harpe", null, null, now) && mouse.Newest == "1.0.0.11" && FirmwareCheck.Take(mouse, "Harpe", Of("1.0.0.12"), null, now) && !FirmwareCheck.Take(mouse, "Harpe", Of("1.0.0.12"), null, now)
              && !FirmwareCheck.Take(mouse, "Keris", Of("1.0.0.19"), null, now) && mouse.Noticed is null, "the mouse: the first answer isn't news, a newer one after it is; another mouse starts over");
        var remind = new FirmwareSettings();
        Check(!FirmwareCheck.TimeToLook(remind, now) && remind.Reminded == now && !FirmwareCheck.TimeToLook(remind, now.AddDays(181)) && FirmwareCheck.TimeToLook(remind, now.AddDays(182)) && !FirmwareCheck.TimeToLook(remind, now.AddDays(189)) && remind.Reminded == now.AddDays(182),
            "the reminder to look yourself: twice a year, not at the start");
        remind.Reminded = now.AddYears(3);
        Check(!FirmwareCheck.TimeToLook(remind, now) && remind.Reminded == now, "a clock that was ahead starts the count again");
        Devices.GipDevice Pad(ushort pid, string? firmware) => new(1, 0x045E, pid, firmware);
        Check(FirmwareCheck.OldController([Pad(0x02EA, "3.1.1221.0")]) == "3.1.1221.0" && FirmwareCheck.OldController([Pad(0x02EA, "5.17.3202.0"), Pad(0x0B12, "4.2.0.0"), Pad(0x02EA, null)]) is null, "an Xbox One S controller below firmware 5 is old; other models aren't judged");
        if (ask)
        {
            var (board, has) = FirmwareCheck.Motherboard() ?? ("", "");
            var newest = Task.Run(() => FirmwareCheck.NewestBiosAsync(board));
            var forMouse = Task.Run(() => FirmwareCheck.NewestForMouseAsync(harpe));
            if (board.Length > 0) Console.WriteLine($"ASUS's newest BIOS for the {board}: {newest.GetAwaiter().GetResult()?.ToString() ?? "not listed"}; here: {has}");
            Console.WriteLine($"ASUS's newest for the {harpe}: {forMouse.GetAwaiter().GetResult()?.ToString() ?? "not listed"}");
            var real = DotnetUpdate.AskAsync().GetAwaiter().GetResult();
            Console.WriteLine($"Microsoft's newest: {real}; inside this exe: {DotnetUpdate.Inside}, {(DotnetUpdate.IsNewer(real.Newest, DotnetUpdate.Inside) ? "older" : "the newest")}");
        }
        return ok ? 0 : 1;
    }
}
