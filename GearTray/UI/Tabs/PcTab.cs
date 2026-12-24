using GearTray.Util;

namespace GearTray.UI.Tabs;

/// <summary>
/// The PC's own settings, as Windows has them: screens, HDR in games, mouse, power, the programs that start by themselves, games; and
/// the hardware, only shown. A change is made at once when something is clicked (there's no Apply), and "Put back"
/// appears next to what GearTray changed. See PcSettings.
/// </summary>
internal sealed class PcTab : SettingsTab
{
    /// <summary>A button that puts one setting back; there only when GearTray has changed it.</summary>
    private sealed class BackButton
    {
        public readonly Button Button;
        private PcSetting? _setting;
        private string? _was;

        public BackButton(Func<PcSetting, string, Task> put)
        {
            Button = Ui.Button("Put back", async (_, _) => { if (_setting is { } s && _was is { } was) await put(s, was); });
            Button.Visible = false;
        }

        public void Show(PcSetting? s, string? was)
        {
            (_setting, _was) = (s, was);
            Button.Visible = s is not null && was is not null;
            if (s is not null && was is not null) Button.Text = $"Put back ({s.Say(was)})";
        }
    }

    private sealed class ScreenRow
    {
        public readonly ComboBox Rate = Combo<int>(90);
        public readonly CheckBox Hdr = new() { Text = "HDR", AutoSize = true, Margin = new Padding(8, 7, 3, 3) };
        public readonly Label About = Section.Caption("");
        public BackButton RateBack = null!, HdrBack = null!;
        public Control Caption = null!, Line = null!;
        public Displays.ScreenInfo? Screen;
    }

    private readonly ScreenRow[] _screens = [.. Enumerable.Range(0, 6).Select(_ => new ScreenRow())];
    private readonly CheckBox _hdrOn = new() { Text = "HDR off on the desktop, and on by itself while a game ticked here runs", AutoSize = true };
    private readonly CheckedListBox _hdrGames = new() { Width = 600, Height = 170, CheckOnClick = true, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly CheckBox _hdrLookUp = new() { Text = "Look up which games have HDR, once per game, in Steam's and Microsoft's stores", AutoSize = true };
    private readonly CheckBox[] _hdrScreens = [.. Enumerable.Range(0, 6).Select(_ => new CheckBox { AutoSize = true, Visible = false, Margin = new Padding(3, 5, 12, 3) })];
    private readonly Label _hdrState = new() { AutoSize = true, MaximumSize = new Size(580, 0), Margin = new Padding(3, 4, 3, 4) };
    private readonly CheckBox _acceleration = new() { Text = "The pointer goes further when you move faster (“Enhance pointer precision”)", AutoSize = true };
    private readonly LabeledSlider _speed = new(1, 20, v => v == 10 ? "10 (Windows' default)" : v.ToString());
    private readonly System.Windows.Forms.Timer _speedSettles = new() { Interval = 400 };
    private readonly ComboBox _plan = Combo<string>(220), _screenOff = Combo<int>(160), _sleep = Combo<int>(160);
    private readonly CheckedListBox _startup = new() { Width = 600, Height = 170, CheckOnClick = true, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly CheckBox _gameMode = new() { Text = "Windows' Game Mode: games go before what runs in the background", AutoSize = true };
    private readonly CheckBox _recording = new() { Text = "Background recording: Windows records all the time, to save the last moments of a game", AutoSize = true };
    private readonly Label _scheduling = new() { AutoSize = true, Margin = new Padding(3, 8, 6, 3) };
    private readonly TextTable _hardware = new();
    private readonly System.Windows.Forms.Timer _hardwareTimer = new() { Interval = 1000 };
    private readonly BackButton _accelerationBack, _speedBack, _planBack, _screenOffBack, _sleepBack, _gameModeBack, _recordingBack;
    private bool _filling;
    private readonly SemaphoreSlim _one = new(1, 1); // one change at a time; a second click waits for the first

    private static readonly int[] Times = [60, 120, 180, 300, 600, 900, 1200, 1500, 1800, 2700, 3600, 7200, 10800, 14400, 18000, 0];

    /// <summary>A list that the mouse wheel doesn't change: scrolling past it on the page must not set anything in Windows.</summary>
    private static ComboBox Combo<T>(int width)
    {
        var c = Ui.Combo<T>();
        c.Width = width;
        c.MouseWheel += (_, e) => ((HandledMouseEventArgs)e).Handled = true;
        return c;
    }

    public PcTab(SettingsForm form, TrayContext tray) : base(form, tray, "pc", "PC")
    {
        Info.Text = "Windows' own settings. A change counts at once, and “Put back” appears next to it. GearTray changes nothing here by itself, except to keep a refresh rate you chose, and to switch HDR for games once you've turned that on.";

        BackButton Back() => new(PutBack);
        var screens = AddSection("screens", "Screens");
        for (int i = 0; i < _screens.Length; i++)
        {
            var row = _screens[i];
            (row.RateBack, row.HdrBack) = (Back(), Back());
            row.Line = screens.Row($"Screen {i + 1}", Section.Line(row.Rate, row.RateBack.Button, row.Hdr, row.HdrBack.Button, row.About));
            row.Caption = screens.Controls[screens.Controls.Count - 2];
            row.Rate.SelectedIndexChanged += async (_, _) => await ChangeRate(row);
            row.Hdr.CheckedChanged += async (_, _) => { if (row.Screen is { } s) await Set(() => new ScreenHdr(s), OnOff(row.Hdr)); };
        }
        screens.Note("A new refresh rate is tried first: without “Keep” within 15 seconds it goes back. GearTray keeps the rate you choose for a screen " +
                     "when your screen keys switch screens (Windows remembers one for each combination of screens), so “Put back” counts for all of them too.");

        var hdr = AddSection("hdr", "HDR in games");
        hdr.Span(_hdrOn);
        hdr.Span(_hdrGames);
        hdr.Span(Section.Line([Section.Caption("On these screens:"), .. _hdrScreens]));
        foreach (var box in _hdrScreens)
            box.CheckedChanged += async (_, _) =>
            {
                if (box.Tag is not GameHdr.HdrScreen screen) return;
                bool use = box.Checked;
                await SetHdr(() => Tray.Hdr.UseScreen(screen.Key, use), use ? $"GearTray switches HDR on the {screen.Name}." : $"GearTray leaves HDR on the {screen.Name} alone.");
            };
        hdr.Span(_hdrLookUp);
        hdr.Span(_hdrState);
        hdr.Note("A game is ticked by itself if its store lists HDR. Some games have HDR without being listed: tick those yourself. HDR stays on until the " +
                 "game has ended, also while you're in another window, because each switch makes the screen black for a moment. Only the main screen " +
                 "is switched, if it's ticked: many screens take HDR but look worse with it. The tray menu has “HDR for the next game” and “HDR for this video”, for once. A game that's missing here can be added under Game " +
                 "mode on the Keyboard tab.");
        _hdrOn.CheckedChanged += async (_, _) =>
        {
            bool on = _hdrOn.Checked;
            await SetHdr(() => Tray.Hdr.SetAutomatic(on), on ? "HDR comes on for the games ticked here." : "GearTray doesn't switch HDR by itself any more.");
        };
        _hdrLookUp.CheckedChanged += async (_, _) =>
        {
            bool on = _hdrLookUp.Checked;
            await SetHdr(() => Tray.Hdr.SetLookUp(on), on ? "Games are looked up." : "Games aren't looked up any more.");
        };
        _hdrGames.ItemCheck += (_, e) =>
        {
            if (_filling || _hdrGames.Items[e.Index] is not Item<HdrGame> { Value: var game }) return;
            bool on = e.NewValue == CheckState.Checked;
            Page.BeginInvoke(async () => await SetHdr(() => Tray.Hdr.Choose(game.Key, on), $"{game.Name}: HDR {(on ? "on" : "off")}."));
        };

        var mouse = AddSection("mouse", "Mouse in Windows");
        (_accelerationBack, _speedBack) = (Back(), Back());
        mouse.Row("Acceleration", Section.Line(_acceleration, _accelerationBack.Button));
        mouse.Row("Pointer speed", Section.Line(_speed, _speedBack.Button));
        mouse.Note("Without acceleration the same movement of your hand always moves the pointer as far, which many prefer for aiming. " +
                   "Many games read the mouse themselves and don't use either. The mouse's own DPI is on the Mouse tab.");
        _acceleration.CheckedChanged += async (_, _) => await Set(() => new MouseAcceleration(), OnOff(_acceleration));
        _speed.ValueChanged += (_, _) => { if (_filling) return; _speedSettles.Stop(); _speedSettles.Start(); };
        _speed.Bar.MouseWheel += (_, e) => ((HandledMouseEventArgs)e).Handled = true; // as for the lists: scrolling past it sets nothing
        _speedSettles.Tick += async (_, _) => { _speedSettles.Stop(); await Set(() => new PointerSpeed(), _speed.Value.ToString()); };

        var power = AddSection("power", "Power");
        (_planBack, _screenOffBack, _sleepBack) = (Back(), Back(), Back());
        power.Row("Power plan", Section.Line(_plan, _planBack.Button));
        power.Row("Screens turn off", Section.Line(_screenOff, _screenOffBack.Button));
        power.Row("The PC sleeps", Section.Line(_sleep, _sleepBack.Button));
        power.Note("The times are the chosen plan's, for when nobody uses the mouse or keyboard (on a laptop: while it's plugged in).");
        _plan.SelectedIndexChanged += async (_, _) => { if (Ui.Value<string>(_plan) is { } plan) await Set(() => new PowerPlan(), plan); };
        _screenOff.SelectedIndexChanged += async (_, _) => await Set(PowerTime.ScreenOff, Ui.Value<int>(_screenOff).ToString());
        _sleep.SelectedIndexChanged += async (_, _) => await Set(PowerTime.Sleep, Ui.Value<int>(_sleep).ToString());

        var startup = AddSection("startup", "Programs that start with Windows");
        startup.Span(_startup);
        startup.Span(Ui.Button("Windows' own list…", (_, _) => OpenWindows("ms-settings:startupapps")));
        startup.Note("Unticked programs stay installed and can still be opened; they only don't start when you sign in. It's the same switch as in Task " +
                     "Manager. Apps from the Microsoft Store are in Windows' own list only. New scheduled tasks, services and drivers are under Insights, " +
                     "This PC; GearTray doesn't switch those.");
        _startup.ItemCheck += (_, e) =>
        {
            if (_filling || _startup.Items[e.Index] is not Item<StartupSwitch> item) return;
            string value = e.NewValue == CheckState.Checked ? "on" : "off";
            Page.BeginInvoke(async () => await Set(() => item.Value, value));
        };

        var games = AddSection("games", "Games");
        (_gameModeBack, _recordingBack) = (Back(), Back());
        games.Span(Section.Line(_gameMode, _gameModeBack.Button));
        games.Span(Section.Line(_recording, _recordingBack.Button));
        games.Span(Section.Line(_scheduling, Ui.Button("Windows' page…", (_, _) => OpenWindows("ms-settings:display-advancedgraphics"))));
        games.Note("Insights compares your games before and after a change here, once there are enough sessions. Graphics scheduling is only shown: " +
                   "Windows doesn't say how it keeps that one, and it takes a restart.");
        _gameMode.CheckedChanged += async (_, _) => await Set(() => RegistrySwitch.GameMode, OnOff(_gameMode));
        _recording.CheckedChanged += async (_, _) => await Set(() => RegistrySwitch.BackgroundRecording, OnOff(_recording));

        var hardware = AddSection("hardware", "Hardware (only shown)");
        _hardware.Columns([190, 440]);
        hardware.Span(_hardware);
        hardware.Note("Fans, clocks, voltages and power limits are set in the graphics card maker's program (the NVIDIA App, say) and in the BIOS. GearTray doesn't touch them.");
        _hardwareTimer.Tick += (_, _) => ShowHardware();

        AddButton("Refresh", Load);
    }

    private static string OnOff(CheckBox box) => box.Checked ? "on" : "off";

    // ---------- changing ----------

    private Task Set(Func<PcSetting> setting, string value) => Do(setting, s => Tray.Pc.Change(s, value), value);
    private Task PutBack(PcSetting s, string was) => s is ScreenRate && _screens.FirstOrDefault(r => r.Screen is { } x && s.Id.EndsWith(x.Key, StringComparison.Ordinal))?.Screen is { } screen
        ? Do(() => s, x => { Tray.Pc.Change(x, was); Tray.Pc.KeepRate(screen.Key, int.Parse(was)); }, was)
        : Do(() => s, x => Tray.Pc.Change(x, was), was);

    /// <summary>One change at a time, off this thread, and then everything as Windows has it.</summary>
    private async Task Do(Func<PcSetting> setting, Action<PcSetting> change, string value)
    {
        if (_filling || TrayContext.PreviewOnly) return;
        await _one.WaitAsync();
        try
        {
            string result;
            try
            {
                result = await Task.Run(() =>
                {
                    var s = setting();
                    try { change(s); return $"{s.Name}: {s.Say(value)}."; }
                    catch (Exception ex)
                    {
                        Log.Warn($"PC setting {s.Name} to {value}: {ex.Message}");
                        return $"{s.Name} wasn't changed: {ex.Message}.";
                    }
                });
            }
            catch (Exception ex) { Log.Error("PC setting", ex); result = "That didn't work: " + ex.Message; }
            if (_startup.IsDisposed) return;
            await Load();
            Status(result);
        }
        finally { _one.Release(); }
    }

    /// <summary>HDR in games: GearTray's own notes, not a setting of Windows, so there's nothing to put back.</summary>
    private async Task SetHdr(Action change, string done)
    {
        if (_filling || TrayContext.PreviewOnly) return;
        try { await Task.Run(() => { change(); _ = Tray.Hdr.LookUpAsync(DateTime.Now); }); }
        catch (Exception ex) { Log.Warn("HDR in games: " + ex.Message); done = $"That couldn't be saved: {ex.Message}"; }
        if (_startup.IsDisposed) return;
        await LoadHdr();
        Status(done);
    }

    /// <summary>A new refresh rate: tried, not saved, until "Keep" is pressed.</summary>
    private async Task ChangeRate(ScreenRow row)
    {
        if (_filling || TrayContext.PreviewOnly || row.Screen is not { } screen) return;
        int want = Ui.Value<int>(row.Rate), was = screen.Hz;
        if (want == was) return;
        await _one.WaitAsync();
        string result;
        try
        {
            Status($"{screen.Name}: trying {want} Hz…");
            was = await Task.Run(() => Tray.Pc.TryRate(screen.Key, want));
            bool keep;
            using (var ask = new KeepChangeForm($"{want} Hz on the {screen.Name}", $"{was} Hz", () => !Tray.Pc.Trying))
                keep = ask.ShowDialog(_startup.IsDisposed ? null : Page.FindForm()) == DialogResult.OK;
            result = await Task.Run(() =>
            {
                if (keep) { Tray.Pc.KeepTrial(); return $"{screen.Name}: {want} Hz."; }
                return Tray.Pc.EndTrial() ? $"{screen.Name}: back to {was} Hz." : $"{screen.Name}: Windows doesn't go back to {was} Hz right now; GearTray tries again every minute.";
            });
        }
        catch (Exception ex)
        {
            Log.Warn($"PC setting {screen.Name} refresh rate to {want} Hz: {ex.Message}");
            result = $"{screen.Name}: the refresh rate wasn't changed: {ex.Message}.";
        }
        try
        {
            if (_startup.IsDisposed) return;
            await Load();
            Status(result);
        }
        finally { _one.Release(); }
    }

    /// <summary>One of the pages of Windows' Settings, with the user's normal rights.</summary>
    private void OpenWindows(string page)
    {
        try { ShellOpen.Open(page); }
        catch (Exception ex) { Log.Warn($"Couldn't open {page}: {ex.Message}"); Status("Windows' Settings couldn't be opened: " + ex.Message); }
    }

    // ---------- showing ----------

    /// <summary>Everything as Windows has it; null for what it doesn't say.</summary>
    private sealed record Now(List<(Displays.ScreenInfo Screen, string? Rate, string? Hdr)> Screens, Found Acceleration, Found Speed,
        Found Plan, List<(Guid Id, string Name)> Plans, Found ScreenOff, Found Sleep, List<(StartupSwitch Program, bool On)> Startup,
        Found GameMode, Found Recording, bool? Scheduling, (double Now, double Default, double Min, double Max)? PowerLimits);
    private readonly record struct Found(PcSetting? Setting, string? Value, string? Was);

    private Now Read()
    {
        T Try<T>(string what, Func<T> read, T otherwise)
        {
            try { return read(); }
            catch (Exception ex) { Log.Warn($"PC tab, {what}: {ex.Message}"); return otherwise; }
        }
        Found Look(string what, Func<PcSetting> make) => Try(what, () => { var s = make(); return new Found(s, s.Read(), Tray.Pc.Original(s)); }, default);
        return new Now(
            Try("screens", () => Displays.Screens().Select(s => (s, Tray.Pc.Original(new ScreenRate(s)), Tray.Pc.Original(new ScreenHdr(s)))).ToList(), []),
            Look("mouse acceleration", () => new MouseAcceleration()), Look("pointer speed", () => new PointerSpeed()),
            Look("power plan", () => new PowerPlan()), Try("power plans", Power.Plans, []), Look("screens off", PowerTime.ScreenOff), Look("sleep", PowerTime.Sleep),
            Try("startup programs", () => StartupSwitch.List().Select(s => (s, s.Read() == "on")).ToList(), []),
            Look("Game Mode", () => RegistrySwitch.GameMode), Look("background recording", () => RegistrySwitch.BackgroundRecording),
            Try("graphics scheduling", Displays.GpuScheduling, null), Try("graphics card power limits", PcStats.GpuPowerLimits, null));
    }

    /// <summary>The games and their ticks as they are.</summary>
    /// <param name="look">Also look what's installed now.</param>
    internal async Task LoadHdr(bool look = false)
    {
        var hdr = Tray.Hdr;
        var (games, screens) = await Task.Run(() => { if (look) hdr.Refresh(); return (hdr.Games(), hdr.Screens()); });
        if (_startup.IsDisposed) return;
        bool filling = _filling;
        _filling = true;
        try
        {
            _hdrOn.Checked = hdr.Automatic;
            _hdrLookUp.Checked = hdr.LookUp;
            for (int i = 0; i < _hdrScreens.Length; i++)
            {
                var screen = i < screens.Count ? screens[i] : null;
                (_hdrScreens[i].Tag, _hdrScreens[i].Text, _hdrScreens[i].Visible) = (screen, screen?.Name ?? "", screen is not null);
                _hdrScreens[i].Checked = screen?.Use == true;
            }
            int top = _hdrGames.TopIndex;
            _hdrGames.Items.Clear();
            foreach (var g in games) _hdrGames.Items.Add(new Item<HdrGame>($"{g.Name}: {About(g)}", g), g.On());
            if (top >= 0 && top < _hdrGames.Items.Count) _hdrGames.TopIndex = top;
            _hdrGames.Height = Math.Clamp(games.Count, 2, 9) * _hdrGames.ItemHeight + 24;
            var now = hdr.Now;
            _hdrState.Text = games.Count == 0 ? "No games found yet. One you play comes on the list by itself."
                : hdr.Automatic && !now.Screen && !TrayContext.PreviewOnly ? "Your main screen has no HDR, or isn't ticked here, so nothing is switched."
                : now.Reason.Length > 0 ? (now.Problem is { } p ? $"HDR couldn't be switched on for {now.Reason}: {p}." : $"HDR is on for {now.Reason}.")
                : hdr.LookUpProblem is { } why ? $"Looking up games didn't work: {why}. GearTray tries again every hour."
                : hdr.Automatic ? "No game that's ticked is running, so HDR is off." : "This is off: GearTray doesn't switch HDR by itself.";
        }
        finally { _filling = filling; }

        static string About(HdrGame g)
        {
            string store = g.Steam is not null ? "Steam" : "its store";
            return g.Choice is bool chosen ? (chosen ? "you switched HDR on" : g.Listed == true ? $"you switched HDR off ({store} lists it)" : "you switched HDR off")
                : g.Listed switch { true => $"{store} lists HDR", false => $"{store} doesn't list HDR", _ => g.Checked is null ? "not looked up yet" : "no store GearTray asks knows it" };
        }
    }

    protected override async Task LoadAsync()
    {
        await LoadHdr(look: true);
        var now = await Task.Run(Read);
        if (_startup.IsDisposed) return;
        _filling = true;
        try
        {
            for (int i = 0; i < _screens.Length; i++)
            {
                var row = _screens[i];
                bool there = i < now.Screens.Count;
                row.Caption.Visible = row.Line.Visible = there;
                row.Screen = there ? now.Screens[i].Screen : null;
                if (row.Screen is not { } s) continue;
                row.Caption.Text = s.Name;
                row.Rate.Items.Clear();
                foreach (int hz in s.Rates) row.Rate.Items.Add(new Item<int>($"{hz} Hz", hz));
                Ui.Select(row.Rate, s.Hz);
                row.Hdr.Enabled = s.Hdr is not null;
                row.Hdr.Checked = s.Hdr == true;
                row.About.Text = $"{s.Width}×{s.Height}{(s.Main ? ", main" : "")}{(s.Hdr is null ? ", no HDR" : "")}";
                row.RateBack.Show(new ScreenRate(s), now.Screens[i].Rate);
                row.HdrBack.Show(new ScreenHdr(s), now.Screens[i].Hdr);
            }
            Box(_acceleration, now.Acceleration, _accelerationBack);
            _speed.Enabled = now.Speed.Value is not null;
            if (int.TryParse(now.Speed.Value, out int speed)) _speed.Value = speed;
            _speedBack.Show(now.Speed.Setting, now.Speed.Was);
            _plan.Items.Clear();
            foreach (var (id, name) in now.Plans) _plan.Items.Add(new Item<string>(name, id.ToString()));
            _plan.Enabled = now.Plan.Value is not null;
            if (now.Plan.Value is { } plan) Ui.Select(_plan, plan, now.Plan.Setting!.Say(plan));
            _planBack.Show(now.Plan.Setting, now.Plan.Was);
            Time(_screenOff, now.ScreenOff, _screenOffBack);
            Time(_sleep, now.Sleep, _sleepBack);
            int top = _startup.TopIndex;
            _startup.Items.Clear();
            foreach (var (program, on) in now.Startup) _startup.Items.Add(new Item<StartupSwitch>($"{program.Title}: {program.Program}", program), on);
            if (top >= 0 && top < _startup.Items.Count) _startup.TopIndex = top;
            _startup.Height = Math.Clamp(now.Startup.Count, 2, 9) * _startup.ItemHeight + 24;
            Box(_gameMode, now.GameMode, _gameModeBack);
            Box(_recording, now.Recording, _recordingBack);
            _scheduling.Text = "Hardware-accelerated GPU scheduling: " + (now.Scheduling switch { true => "on", false => "off", _ => "this graphics card or its driver has none" });
        }
        finally { _filling = false; }
        _limits = now.PowerLimits;
        ShowHardware();

        static void Box(CheckBox box, Found f, BackButton back)
        {
            box.Enabled = f.Value is not null;
            box.Checked = f.Value == "on";
            back.Show(f.Setting, f.Was);
        }
        static void Time(ComboBox list, Found f, BackButton back)
        {
            list.Items.Clear();
            foreach (int t in Times) list.Items.Add(new Item<int>(PowerTime.Time(t), t));
            list.Enabled = f.Value is not null;
            if (int.TryParse(f.Value, out int seconds)) Ui.Select(list, seconds, PowerTime.Time(seconds));
            back.Show(f.Setting, f.Was);
        }
    }

    private void ShowHardware()
    {
        var stats = TrayContext.PreviewOnly ? PcStats.Read() : Tray.Sampler.Latest?.Stats;
        var rows = new List<string[]>();
        if (stats is null) rows.Add(["", "Reading…"]);
        else
        {
            void Row(string what, string? value) { if (value is not null) rows.Add([what, value]); }
            Row("Graphics card", stats.Gpu is null ? "no NVIDIA card, or its driver doesn't answer" : $"{stats.Gpu}% busy, {stats.GpuTemp} °C");
            Row("Its power", stats.GpuPowerW is not double w ? null : $"{w:0} W" + (_limits is { } l
                ? $" of {l.Now:0} W" + (Math.Abs(l.Now - l.Default) >= 1 ? $" (normally {l.Default:0} W; the card allows {l.Min:0}–{l.Max:0} W)" : $" (the card allows {l.Min:0}–{l.Max:0} W)") : ""));
            Row("Its fan", stats.GpuFan is not int fan ? null : fan == 0 ? "stopped (it's cool enough)" : $"{fan}%");
            Row("Its clocks", stats.GpuClockMhz is not int c ? null : $"{c} MHz, memory {stats.GpuMemClockMhz} MHz");
            Row("What holds it back", stats.Gpu is null ? null : stats.GpuLimit switch { "power" => "its power limit", "thermal" => "heat", "idle" => "nothing to do", _ => "nothing" });
            Row("Processor", $"{stats.Cpu}% busy" + (stats.CpuTemp is int t ? $", {t} °C" : ""));
            Row("Memory", $"{stats.RamUsedGb:0.0} of {stats.RamTotalGb:0} GB in use");
            if (_memory is null) _memory = History.ReadHardware(Tray.History.Directory).GetValueOrDefault("Memory modules") ?? "";
            Row("Its modules", _memory.Length > 0 ? _memory : null);
        }
        _hardware.SetRows(rows);
    }

    private string? _memory;
    private (double Now, double Default, double Min, double Max)? _limits; // read with everything else: asking can wait for the driver

    public override void Activated()
    {
        Tray.ShowHardware(true);
        _hardwareTimer.Start();
        if (_one.CurrentCount > 0) _ = Load(); // it may have been changed in Windows meanwhile
    }

    public override void Deactivated()
    {
        _hardwareTimer.Stop();
        Tray.ShowHardware(false);
    }

    public override void Closed()
    {
        _hardwareTimer.Dispose();
        bool waiting = _speedSettles.Enabled;
        _speedSettles.Dispose();
        // The slider just moved: what it says is still set.
        if (waiting && !TrayContext.PreviewOnly && _speed.Value.ToString() is var speed)
            _ = Task.Run(() => { try { Tray.Pc.Change(new PointerSpeed(), speed); } catch (Exception ex) { Log.Warn("PC setting Pointer speed: " + ex.Message); } });
    }
}
