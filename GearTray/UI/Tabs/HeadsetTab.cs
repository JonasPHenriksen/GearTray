using GearTray.Devices;
using GearTray.Util;

namespace GearTray.UI.Tabs;

/// <summary>
/// Arctis Nova Pro Wireless: noise control, sound, microphone, equalizer, line out / stream mix, Bluetooth, wireless,
/// power and base station (incl. GearTray's own screen), firmware.
/// </summary>
internal sealed class HeadsetTab : SettingsTab
{
    private readonly RadioButton _ncAnc = new() { Text = "Noise cancelling", AutoSize = true };
    private readonly RadioButton _ncTrans = new() { Text = "Transparency", AutoSize = true };
    private readonly RadioButton _ncOff = new() { Text = "Off", AutoSize = true };
    private readonly LabeledSlider _transparency = new(1, 10);
    private readonly LabeledSlider _volume = new(0, 100, v => $"{v}%");
    private readonly ComboBox _gain = Ui.Combo(new Item<bool>("Low", false), new("High (for high-impedance listening)", true));
    private readonly CheckBox _follow = new() { Text = "Switch Windows' sound output when the headset is turned on or off", AutoSize = true };
    private readonly ComboBox _outputOn = Ui.Combo<string>(), _outputOff = Ui.Combo<string>();
    private readonly Label _followNote;
    private bool _fillingOutputs;
    private readonly ComboBox _sidetone =Ui.Combo(new Item<int>("Off", 0), new("Low", 1), new("Medium", 2), new("High", 3));
    private readonly LabeledSlider _micVol = new(1, 10);
    private readonly LabeledSlider _micLed = new(1, 10);
    private readonly ComboBox _eq = Ui.Combo(ArctisNovaProWireless.EqPresetNames.Select((n, i) => new Item<int>(n, i)).ToArray());
    private readonly TrackBar[] _eqBands = new TrackBar[10];
    private readonly ComboBox _lineOut = Ui.Combo(new Item<bool>("ChatMix (game and chat)", false), new("Stream mix (what your stream hears)", true));
    private readonly LabeledSlider _streamMain = new(0, 100, v => $"{v}%"), _streamAux = new(0, 100, v => $"{v}%"), _streamMic = new(0, 100, v => $"{v}%");
    private readonly Label _btStatus = new() { AutoSize = true };
    private readonly CheckBox _btAuto = new() { Text = "Turn Bluetooth on together with the headset", AutoSize = true };
    private readonly ComboBox _btCall = Ui.Combo(new Item<int>("Do nothing", 0), new("Lower other audio (−12 dB)", 1), new("Mute other audio", 2));
    private readonly ComboBox _wireless = Ui.Combo(new Item<bool>("Speed (lowest delay)", false), new("Range (farther, more stable)", true));
    private readonly ComboBox _autoOff = Ui.Combo(ArctisNovaProWireless.AutoOffMinutes.Select((m, i) => new Item<int>(m == 0 ? "Never" : $"{m} min", i)).ToArray());
    private readonly LabeledSlider _oled = new(1, 10);
    private readonly ComboBox _dim = Ui.Combo(ArctisNovaProWireless.DimMinutes.Select((m, i) => new Item<int>(m == 0 ? "Never" : $"{m} min", i)).ToArray());
    private readonly ComboBox _home = Ui.Combo(new Item<bool>("Detailed", false), new("Simple", true));
    private readonly Label _chatMix = new() { AutoSize = true };
    private readonly CheckBox _dashboard = new() { Text = "Show GearTray's screen: clock, date, network speed, volume and sound", AutoSize = true };
    private readonly CheckBox _screenMedia = new() { Text = "Now playing, while music or video plays", AutoSize = true };
    private readonly CheckBox _screenStats = new() { Text = "PC stats, while a game runs", AutoSize = true };
    private readonly CheckBox _screenPopups = new() { Text = "Pop-ups for game mode, program profiles and the controller", AutoSize = true };
    private readonly CheckBox _darkAsleep = new() { Text = "Leave the screen dark while the PC sleeps (not the base station's own screen)", AutoSize = true };
    private readonly CheckBox _shift = new() { Text = "Move the picture by a pixel every minute", AutoSize = true };
    private readonly CheckBox _offIdle = new() { Text = "Turn the screen off after", AutoSize = true, Margin = new Padding(3, 6, 0, 3) };
    private readonly NumericUpDown _offIdleMinutes = new() { Minimum = 1, Maximum = 240, Width = 60 };
    private Button? _burnTest;
    private readonly NumericUpDown _secHome = PageSeconds(), _secMedia = PageSeconds(), _secStats = PageSeconds();
    private readonly TextBox _pingHost = new() { Width = 130, PlaceholderText = "e.g. 192.168.50.10" };
    private readonly TextBox _weatherPlace = new() { Width = 130, PlaceholderText = "e.g. Copenhagen" };
    private readonly Label _weatherFound = Section.Caption("");
    private readonly System.Windows.Forms.Timer _weatherLookup = new() { Interval = 900 }; // after the last key

    private static NumericUpDown PageSeconds() => new() { Minimum = 2, Maximum = 300, Width = 52, Margin = new Padding(3, 5, 10, 3) };
    private readonly Label _firmware = new() { AutoSize = true, MaximumSize = new Size(560, 0) };
    private readonly Button _apply, _reload;
    private HeadsetState? _have;

    public HeadsetTab(SettingsForm form, TrayContext tray) : base(form, tray, "headset", "Headset")
    {
        var noise = AddSection("noise", "Noise control");
        noise.Row("Mode", Section.Line(_ncAnc, _ncTrans, _ncOff));
        noise.Row("Transparency level", _transparency);

        _gain.Width = 280;
        var sound = AddSection("sound", "Sound");
        sound.Row("Volume", _volume);
        sound.Row("Headphone gain", _gain);
        sound.Note("Volume is the same as turning the base station's dial.");

        var follow = AddSection("follow", "Sound follows the headset");
        _outputOn.Width = _outputOff.Width = 320;
        follow.Span(_follow);
        follow.Row("While it's on", _outputOn);
        follow.Row("While it's off", _outputOff);
        _followNote = follow.Note("");
        follow.Note("Turn the headset on and what plays on the other output moves to it. Turn it off and sound moves away after ten " +
                    "seconds, so swapping the battery doesn't count. An output you pick by hand stays until then, and programs set to an " +
                    "output of their own, and the microphone, are left alone. Windows has no official way for a program to do this, so a " +
                    "Windows update could stop it from working.");
        _follow.CheckedChanged += (_, _) => SaveFollow();
        _outputOn.SelectedIndexChanged += (_, _) => SaveFollow();
        _outputOff.SelectedIndexChanged += (_, _) => SaveFollow();

        var mic = AddSection("mic", "Microphone");
        mic.Row("Mic volume", _micVol);
        mic.Row("Sidetone (hear yourself)", _sidetone);
        mic.Row("Muted-mic light", _micLed);

        var eq = AddSection("eq", "Equalizer");
        eq.Row("Preset", _eq);
        var bands = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(8, 0, 0, 0) };
        for (int i = 0; i < 10; i++)
        {
            var bar = new TrackBar
            {
                Orientation = Orientation.Vertical, Minimum = -20, Maximum = 20, TickStyle = TickStyle.None,
                AutoSize = false, Width = 36, Height = 120, SmallChange = 1, LargeChange = 4, BackColor = Theme.Page,
            };
            var value = new Label { AutoSize = false, Width = 44, Height = 18, TextAlign = ContentAlignment.MiddleCenter, Text = "0" };
            bar.ValueChanged += (_, _) => value.Text = (bar.Value / 2.0).ToString("+0.#;-0.#;0");
            var col = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Margin = new Padding(0) };
            col.Controls.Add(bar);
            col.Controls.Add(value);
            col.Controls.Add(new Label { Text = (i + 1).ToString(), AutoSize = false, Width = 44, Height = 18, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.Dim });
            _eqBands[i] = bar;
            bands.Controls.Add(col);
        }
        eq.Span(bands);
        eq.Note("Custom EQ: 10 bands from bass (1) to treble (10), ±10 dB; choose “Custom” to use them. The game presets are SteelSeries' own tunings.");
        _eq.SelectedIndexChanged += (_, _) => UpdateControls();

        var line = AddSection("lineout", "Line out and stream mix");
        line.Row("Line out sends", _lineOut);
        line.Row("Stream: game", _streamMain);
        line.Row("Stream: aux input", _streamAux);
        line.Row("Stream: microphone", _streamMic);
        line.Note("The base station's line-out jack carries either the ChatMix balance or a separate mix for streaming/recording.");
        _lineOut.SelectedIndexChanged += (_, _) => UpdateControls();

        var bt = AddSection("bluetooth", "Bluetooth");
        bt.Row("Now", _btStatus);
        bt.Row("At power-on", _btAuto);
        bt.Row("During phone calls", _btCall);

        var wireless = AddSection("wireless", "Wireless connection");
        wireless.Row("Mode", _wireless);

        var power = AddSection("power", "Power and base station");
        power.Row("Turn headset off after", _autoOff);
        power.Row("Screen brightness", _oled);
        power.Row("Dim the screen after", _dim);
        power.Row("Home screen", _home);
        power.Span(_chatMix);

        var screen = AddSection("screen", "Base station screen");
        screen.Span(_dashboard);
        foreach (var page in new[] { _screenMedia, _screenStats, _screenPopups })
        {
            page.Margin = new Padding(24, 2, 3, 2);
            screen.Span(page);
        }
        screen.Row("Seconds per page", Section.Line(
            Section.Caption("Home"), _secHome, Section.Caption("Now playing"), _secMedia, Section.Caption("PC stats"), _secStats));
        screen.Row("Server to ping", Section.Line(_pingHost, Section.Caption("IP address or name; leave empty for none")));
        screen.Row("Weather for", Section.Line(_weatherPlace, _weatherFound));
        screen.Note("Replaces the base station's normal screen while GearTray runs. The home page (clock, date, download and upload " +
                    "speed, volume, headset and mouse battery, and the weather) is always there; now playing and PC stats join it " +
                    "only while they apply, and the pages take turns, each staying up for the seconds set above (a new song shows " +
                    "right away). The server is pinged every second and shows next to the date as \"Server: On\", or \"Off\" after " +
                    "two missed answers in a row. The weather comes from Open-Meteo (open-meteo.com, free, no account) every 15 " +
                    "minutes. The screen steps aside for a few seconds whenever you turn a knob, and gives the screen back when " +
                    "you untick it or exit GearTray.");

        var burn = AddSection("burnin", "Burn-in protection");
        burn.Span(_shift);
        burn.Span(Section.Line(_offIdle, _offIdleMinutes, Section.Caption("minutes without mouse or keyboard use")));
        burn.Span(_darkAsleep);
        _burnTest = Ui.Button("Burn-in test", async (_, _) => await BurnInTest());
        burn.Row("Check for burn-in", Section.Line(_burnTest, Section.Caption("every pixel lit at full brightness for a minute")));
        burn.Note("The base station's screen is an OLED: pixels that stay lit wear and go dimmer. These keep GearTray's screen " +
                  "from wearing the same pixels all day. The screen comes back as soon as you touch the mouse or keyboard, and " +
                  "never goes off while a game runs (a controller doesn't count as input to Windows) or a video plays " +
                  "(anything that keeps your monitor on, like Netflix or YouTube). Without \"leave dark\", " +
                  "the base station's own screen shows while the PC sleeps. The burn-in test shows worn areas as darker " +
                  "shapes; click it again to end it early.");
        _shift.Checked = Tray.Settings.HeadsetScreen.ShiftPicture;
        _offIdle.Checked = Tray.Settings.HeadsetScreen.OffWhenIdle;
        _offIdleMinutes.Value = Math.Clamp(Tray.Settings.HeadsetScreen.OffWhenIdleMinutes, 1, 240);
        _offIdleMinutes.Enabled = _offIdle.Checked;
        _shift.CheckedChanged += (_, _) => { Tray.Settings.HeadsetScreen.ShiftPicture = _shift.Checked; Tray.SaveSettings(); };
        _offIdle.CheckedChanged += (_, _) =>
        {
            Tray.Settings.HeadsetScreen.OffWhenIdle = _offIdle.Checked;
            Tray.SaveSettings();
            _offIdleMinutes.Enabled = _offIdle.Checked && _dashboard.Checked;
        };
        _offIdleMinutes.ValueChanged += (_, _) => { Tray.Settings.HeadsetScreen.OffWhenIdleMinutes = (int)_offIdleMinutes.Value; Tray.SaveSettingsSoon(); };
        var screenSettings = Tray.Settings.HeadsetScreen;
        _dashboard.Checked = screenSettings.Dashboard;
        _screenMedia.Checked = screenSettings.ShowNowPlaying;
        _screenStats.Checked = screenSettings.ShowPcStats;
        _screenPopups.Checked = screenSettings.ShowPopups;
        _darkAsleep.Checked = screenSettings.DarkWhileAsleep;
        _secHome.Value = Math.Clamp(screenSettings.ClockSeconds, 2, 300);
        _secMedia.Value = Math.Clamp(screenSettings.NowPlayingSeconds, 2, 300);
        _secStats.Value = Math.Clamp(screenSettings.PcStatsSeconds, 2, 300);
        _secHome.ValueChanged += (_, _) => { Tray.Settings.HeadsetScreen.ClockSeconds = (int)_secHome.Value; Tray.SaveSettingsSoon(); };
        _secMedia.ValueChanged += (_, _) => { Tray.Settings.HeadsetScreen.NowPlayingSeconds = (int)_secMedia.Value; Tray.SaveSettingsSoon(); };
        _secStats.ValueChanged += (_, _) => { Tray.Settings.HeadsetScreen.PcStatsSeconds = (int)_secStats.Value; Tray.SaveSettingsSoon(); };
        _pingHost.Text = screenSettings.PingHost;
        _pingHost.TextChanged += (_, _) => { Tray.Settings.HeadsetScreen.PingHost = _pingHost.Text.Trim(); Tray.SaveSettingsSoon(); };

        _weatherPlace.Text = screenSettings.WeatherPlace;
        _weatherFound.Text = screenSettings.WeatherLatitude is not null ? screenSettings.WeatherFound
            : screenSettings.WeatherPlace.Length > 0 ? "not found" : WeatherHint;
        _weatherPlace.TextChanged += (_, _) => { _weatherLookup.Stop(); _weatherLookup.Start(); };
        _weatherLookup.Tick += async (_, _) =>
        {
            _weatherLookup.Stop();
            if (!_weatherPlace.IsDisposed) await LookUpWeather();
        };
        void UpdatePageBoxes()
        {
            _screenMedia.Enabled = _screenStats.Enabled = _screenPopups.Enabled = _darkAsleep.Enabled = _secHome.Enabled = _secMedia.Enabled =
            _secStats.Enabled = _pingHost.Enabled = _weatherPlace.Enabled = _shift.Enabled = _offIdle.Enabled = _dashboard.Checked;
            _offIdleMinutes.Enabled = _dashboard.Checked && _offIdle.Checked;
        }
        _updatePageBoxes = UpdatePageBoxes;
        UpdatePageBoxes();
        _dashboard.CheckedChanged += (_, _) =>
        {
            Tray.Settings.HeadsetScreen.Dashboard = _dashboard.Checked;
            Tray.SaveSettings();
            Tray.ApplyHeadsetScreen();
            UpdatePageBoxes();
        };
        _screenMedia.CheckedChanged += (_, _) => { Tray.Settings.HeadsetScreen.ShowNowPlaying = _screenMedia.Checked; Tray.SaveSettings(); };
        _screenStats.CheckedChanged += (_, _) => { Tray.Settings.HeadsetScreen.ShowPcStats = _screenStats.Checked; Tray.SaveSettings(); };
        _screenPopups.CheckedChanged += (_, _) => { Tray.Settings.HeadsetScreen.ShowPopups = _screenPopups.Checked; Tray.SaveSettings(); };
        _darkAsleep.CheckedChanged += (_, _) => { Tray.Settings.HeadsetScreen.DarkWhileAsleep = _darkAsleep.Checked; Tray.SaveSettings(); };

        var info = AddSection("firmware", "Firmware");
        info.Span(_firmware);

        _apply = AddButton("Apply to headset", Apply);
        _reload = AddButton("Reload", Load);
        WatchEdits(noise, sound, mic, eq, line, bt, wireless, power); // the base station screen's settings apply right away
    }

    private readonly Action _updatePageBoxes;

    /// <summary>The outputs there are now, and the two chosen ones. Nothing chosen yet: the headset, and the first other one.</summary>
    private void FillOutputs()
    {
        List<SoundOutput> outputs = [];
        string? failed = null;
        try { outputs = SoundOutputs.List(); }
        catch (Exception ex) { failed = ex.Message; Log.Warn("Sound outputs: " + ex.Message); }
        var s = Tray.Settings.HeadsetSound;
        var headset = outputs.FirstOrDefault(o => o.Name.Contains("Arctis", StringComparison.OrdinalIgnoreCase));
        _fillingOutputs = true;
        try
        {
            _follow.Checked = s.Follow;
            foreach (var (combo, id, name, first) in new[] { (_outputOn, s.OnId, s.OnName, headset), (_outputOff, s.OffId, s.OffName, outputs.FirstOrDefault(o => o != headset)) })
            {
                combo.Items.Clear();
                foreach (var o in outputs) combo.Items.Add(new Item<string>(o.Name, o.Id));
                if (id.Length == 0) { if (first is not null) Ui.Select(combo, first.Id); }
                else Ui.Select(combo, SoundOutputs.Find(outputs, id, name)?.Id ?? id, $"{name} (not there now)");
            }
        }
        finally { _fillingOutputs = false; }
        // Switched on without outputs of its own (with --setting, say): the ones shown are the ones used.
        if (s.Follow && (s.OnId.Length == 0 || s.OffId.Length == 0) && _outputOn.SelectedItem is not null && _outputOff.SelectedItem is not null) SaveFollow();
        ShowFollowState(failed is null ? null : "Windows didn't list its sound outputs: " + failed);
    }

    private void ShowFollowState(string? problem = null)
    {
        _outputOn.Enabled = _outputOff.Enabled = _follow.Enabled && _follow.Checked;
        problem ??= !_follow.Checked ? null
            : _outputOn.SelectedItem is null || _outputOff.SelectedItem is null ? "Choose an output for both: without, nothing switches."
            : _outputOn.SelectedIndex == _outputOff.SelectedIndex ? "Choose two different outputs: with these, nothing switches."
            : Tray.SoundProblem is string p ? "The last switch didn't work: " + p : null;
        _followNote.Text = problem ?? "";
        _followNote.Visible = problem is not null;
    }

    private void SaveFollow()
    {
        if (_fillingOutputs) return;
        var s = Tray.Settings.HeadsetSound;
        if (_follow.Checked && !s.Follow) s.WasOn = null; // starts from how the headset is now, not from when this was last on
        s.Follow = _follow.Checked;
        if (_outputOn.SelectedItem is Item<string> on && on.Value != s.OnId) (s.OnId, s.OnName) = (on.Value, on.Text);
        if (_outputOff.SelectedItem is Item<string> off && off.Value != s.OffId) (s.OffId, s.OffName) = (off.Value, off.Text);
        Tray.SaveSettings();
        Tray.ApplyHeadsetSound();
        ShowFollowState();
    }

    /// <summary>Closing the window right after typing a town: it's still looked up.</summary>
    public override void Closed()
    {
        bool waiting = _weatherLookup.Enabled;
        _weatherLookup.Dispose();
        if (waiting) _ = LookUpWeather();
    }

    private async Task LookUpWeather()
    {
        string typed = _weatherPlace.Text.Trim();
        var s = Tray.Settings.HeadsetScreen;
        if (typed == s.WeatherPlace && (typed.Length == 0 || s.WeatherLatitude is not null)) return; // nothing new
        WeatherPlace? found = null;
        string? failed = null;
        if (typed.Length > 0)
        {
            _weatherFound.Text = "looking it up…";
            try { found = await Weather.FindPlace(typed); }
            catch (Exception ex) { failed = ex.Message; }
            if (!_weatherPlace.IsDisposed && _weatherPlace.Text.Trim() != typed) return; // typed on; that lookup follows
        }
        s.WeatherPlace = typed;
        s.WeatherFound = found?.Label ?? "";
        s.WeatherLatitude = found?.Latitude;
        s.WeatherLongitude = found?.Longitude;
        Tray.SaveSettings();
        if (_weatherFound.IsDisposed) return;
        _weatherFound.Text = typed.Length == 0 ? WeatherHint : found?.Label ?? (failed is null ? "not found" : "couldn't look it up: " + failed);
    }

    private const string WeatherHint = "a town or city; leave empty for none";

    private async Task BurnInTest()
    {
        if (Tray.ScreenTestRunning) { await Tray.ScreenBurnInTestAsync(); return; } // ends the running test
        _burnTest!.Text = "End the test";
        Status("Burn-in test: every pixel lit for a minute. Darker shapes are burn-in.");
        try
        {
            await Tray.ScreenBurnInTestAsync();
            Status("Burn-in test done; brightness and screen are back.");
        }
        catch (Exception ex) { Status("Burn-in test didn't work: " + ex.Message); }
        finally { if (!_burnTest.IsDisposed) _burnTest.Text = "Burn-in test"; }
    }

    private ArctisNovaProWireless? Headset =>Tray.Devices.Get<ArctisNovaProWireless>() is { Connected: true } h ? h : null;

    private void UpdateControls()
    {
        bool custom = _eq.Enabled && Ui.Value<int>(_eq) == 4;
        foreach (var b in _eqBands) b.Enabled = custom;
        bool stream = _lineOut.Enabled && Ui.Value<bool>(_lineOut);
        _streamMain.Enabled = _streamAux.Enabled = _streamMic.Enabled = stream;
    }

    protected override async Task LoadAsync()
    {
        _have = null;
        FillOutputs(); // first: the choice shows also while the base station isn't there
        if (Headset is not { } h) { Unavailable("Base station not connected."); return; }
        try
        {
            var (s, fw) = await Tray.Devices.RunAsync(() =>
            {
                string[]? firmware = null;
                try { firmware = h.ReadFirmware(); } catch (Exception ex) { Log.Warn("Headset firmware: " + ex.Message); }
                return (h.ReadState(), firmware);
            });
            _have = s;
            Info.Text = (s.HeadsetOnline ? $"Headset on · battery {s.BatteryPercent}%{(s.Charging ? " (charging)" : "")}" : "Headset is off")
                + (s.SpareBatteryPercent is int sp ? $" · spare battery in the base station {sp}%" : "");
            _ncAnc.Checked = s.Noise == NoiseMode.NoiseCancelling;
            _ncTrans.Checked = s.Noise == NoiseMode.Transparency;
            _ncOff.Checked = s.Noise == NoiseMode.Off;
            _transparency.Value = s.TransparencyLevel;
            _volume.Value = s.VolumePercent;
            Ui.Select(_gain, s.HighGain);
            Ui.Select(_sidetone, s.Sidetone, $"Level {s.Sidetone}");
            _micVol.Value = s.MicVolume;
            _micLed.Value = s.MicLedBrightness;
            Ui.Select(_eq, s.EqPreset, $"Preset {s.EqPreset}");
            for (int i = 0; i < 10; i++) _eqBands[i].Value = Math.Clamp((int)Math.Round(s.EqBandsDb[i] * 2), -20, 20);
            Ui.Select(_lineOut, s.LineOutStreamMix);
            _streamMain.Value = s.StreamMain;
            _streamAux.Value = s.StreamAux;
            _streamMic.Value = s.StreamMic;
            _btStatus.Text = s.BluetoothMode switch
            {
                4 => s.BluetoothStatus == 1 ? "on, connected" : "on",
                2 => "pairing",
                _ => "off",
            };
            _btAuto.Checked = s.BluetoothAutoOn;
            Ui.Select(_btCall, s.BluetoothCall);
            Ui.Select(_wireless, s.WirelessRange);
            Ui.Select(_autoOff, s.AutoOffIndex, $"Setting {s.AutoOffIndex}");
            _oled.Value = s.OledBrightness;
            Ui.Select(_dim, s.DimTimerIndex, $"Setting {s.DimTimerIndex}");
            Ui.Select(_home, s.HomeScreenSimple);
            _chatMix.Text = $"ChatMix dial: game {s.ChatMixGame}% · chat {s.ChatMixChat}%";
            _firmware.Text = fw is null ? "Not reported." :
                $"Base station: DSP {fw[0]}, controller {fw[1]}. Headset: {fw[2]}, Bluetooth {fw[3]}.";
            _dashboard.Enabled = h.CanDrawScreen;
            EnableInputs(Body, true);
            _dashboard.Enabled = h.CanDrawScreen;
            _apply.Enabled = true;
            UpdateControls();
            _updatePageBoxes();
            ShowFollowState();
        }
        catch (Exception ex) { Unavailable("Couldn't read the base station: " + ex.Message); }
    }

    private void Unavailable(string message)
    {
        Info.Text = message;
        EnableInputs(Body, false);
        _apply.Enabled = false;
        _reload.Enabled = true;
    }

    private async Task Apply()
    {
        if (Headset is not { } h || _have is null) return;
        var have = _have;
        var want = have.Clone();
        want.Noise = _ncAnc.Checked ? NoiseMode.NoiseCancelling : _ncTrans.Checked ? NoiseMode.Transparency : NoiseMode.Off;
        want.TransparencyLevel = _transparency.Value;
        want.VolumePercent = _volume.Value;
        want.HighGain = Ui.Value<bool>(_gain);
        want.Sidetone = Ui.Value<int>(_sidetone);
        want.MicVolume = _micVol.Value;
        want.MicLedBrightness = _micLed.Value;
        want.EqPreset = Ui.Value<int>(_eq);
        want.EqBandsDb = _eqBands.Select(b => b.Value / 2.0).ToArray();
        want.LineOutStreamMix = Ui.Value<bool>(_lineOut);
        want.StreamMain = _streamMain.Value;
        want.StreamAux = _streamAux.Value;
        want.StreamMic = _streamMic.Value;
        want.BluetoothAutoOn = _btAuto.Checked;
        want.BluetoothCall = Ui.Value<int>(_btCall);
        want.WirelessRange = Ui.Value<bool>(_wireless);
        want.AutoOffIndex = Ui.Value<int>(_autoOff);
        want.OledBrightness = _oled.Value;
        want.DimTimerIndex = Ui.Value<int>(_dim);
        want.HomeScreenSimple = Ui.Value<bool>(_home);
        if (await Run("Saving to the base station…", () => h.ApplyState(want, have)))
        {
            await Load();
            Tray.RefreshSoon();
            Tray.DeviceChanged();
            Status("Saved to the base station.");
        }
    }
}
