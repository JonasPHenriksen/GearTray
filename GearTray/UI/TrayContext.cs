using System.Runtime.InteropServices;
using GearTray.Devices;
using GearTray.Effects;
using GearTray.Input;
using GearTray.Util;
using Microsoft.Win32;

namespace GearTray.UI;

/// <summary>
/// The tray icon and everything that runs in the background: battery badge and warnings, device watching,
/// keyboard lighting (hardware or software effects, dark when idle / screen off), game mode, key remaps and the
/// mouse's low-battery light.
/// </summary>
public sealed partial class TrayContext : ApplicationContext
{
    // Created first so WinForms installs its SynchronizationContext before we capture it.
    private readonly ContextMenuStrip _menu = new();
    private readonly SynchronizationContext _ui;
    private readonly NotifyIcon _icon;
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 60_000 };
    private readonly System.Windows.Forms.Timer _rescanTimer = new() { Interval = 1500 };
    private readonly System.Windows.Forms.Timer _idleTimer = new() { Interval = 1000 };
    /// <summary>Waits for device changes to settle before putting the Xbox button light back.</summary>
    private readonly System.Windows.Forms.Timer _lightTimer = new() { Interval = 2500 };
    /// <summary>Writes settings changed by a slider or a typed text once the changes pause (see SaveSettingsSoon).</summary>
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 500 };
    /// <summary>Waits for a change of the screens to settle before the Ambient effect looks for its screen again.</summary>
    private readonly System.Windows.Forms.Timer _screensTimer = new() { Interval = 2000 };
    private bool _exiting;
    private long _taskbarLoggedAt = -60_001;
    /// <summary>Null in preview mode: its window would answer messages meant for the real GearTray.</summary>
    private readonly DeviceChangeWindow? _deviceWatcher;
    private readonly EffectEngine _effects;
    private readonly KeyboardHook _hook = new();
    private readonly GameDetector _games;
    private readonly BaseStationScreen _screen;
    private readonly HeadsetSound _sound;
    private SettingsForm? _form;
    private Icon? _currentIcon;
    /// <summary>The Wacom tablet's pen as the cursor (null in the preview, which must not move the cursor).</summary>
    private readonly PenDriver? _pen;

    public DeviceManager Devices { get; }
    public AppSettings Settings { get; }
    public Task Started { get; }
    /// <summary>Reads the PC's load once a second for the base-station screen and the history.</summary>
    public PcSampler Sampler { get; }
    /// <summary>The PC's history (Insights tab).</summary>
    public History History { get; }

    /// <summary>Where the history is read from and written to (another folder only for the --screenshot preview).</summary>
    public static string? HistoryDirectoryOverride { get; set; }

    /// <summary>
    /// Set before construction by --screenshot, which renders the settings tabs while the installed GearTray keeps running:
    /// devices are read for the tabs, but nothing is written to a device, the registry, the settings or the history, and
    /// there is no tray icon or notification.
    /// </summary>
    public static bool PreviewOnly { get; set; }

    /// <summary>Raised on the UI thread when game mode turns on or off.</summary>
    public event Action? GameModeChanged;
    /// <summary>Raised on the UI thread when the program in front or the active program profile changes.</summary>
    public event Action? ProfileChanged;

    // last known state
    private BatteryInfo? _mouseBattery;
    private DateTime _mouseBatteryAt;   // UTC of the last real reading of _mouseBattery
    private bool _mouseAsleep;
    private MouseBatteryLook _mouseLook;
    private enum MouseBatteryLook { Dark, Low, Charged }
    private HeadsetState? _headset;
    /// <summary>Every connected Xbox controller (XInput slot 0–3) and its battery (null: not reported).</summary>
    private List<(int Slot, PadBattery? Battery)> _controllers = [];
    private bool _controllerConnected;
    private readonly HashSet<int> _controllerLowShown = [];
    /// <summary>Last states shown as base-station pop-ups (null until first known, so startup shows none).</summary>
    private bool? _gameModeShown, _controllerShown;
    private BatteryInfo? _tabletBattery;
    private bool _mouseLowShown, _headsetLowShown, _refreshing;
    private bool _displayOn = true, _idle;
    private bool? _gameModeApplied;
    private int? _mouseProfileBefore, _eqBefore;

    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    public TrayContext()
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        // The preview only looks: Load makes a backup copy, and sets a broken file aside.
        Settings = PreviewOnly ? SettingsStore.Peek<AppSettings>() ?? new AppSettings() : SettingsStore.Load<AppSettings>();
        _ownLightDark = Settings.KeyboardTurnedDown ? null : false;
        Theme.Set(Settings.DarkMode);
        WacomIntuos.MaySetDataMode = !PreviewOnly; // before the first scan opens the tablet
        Devices = DeviceManager.CreateDefault();
        if (!PreviewOnly && Devices.Get<WacomIntuos>() is { } tablet)
        {
            _pen = new PenDriver(tablet);
            // The battery comes by itself about once a second; the tray only needs to hear when it changes.
            tablet.BatteryChanged += () => _ui.Post(_ => RefreshStatus(), null);
        }
        _effects = new EffectEngine(Devices);
        Sampler = new PcSampler(() => _games?.RunningGame(), SamplerNeedsNow);
        History = new History(HistoryDirectoryOverride ?? History.DefaultDirectory, () => Settings.History, () => Devices.Devices,
            path => GameDetector.IsGamePath(path, Settings.KeyboardFeatures.ExtraGames, Settings.KeyboardFeatures.IgnoredApps));
        StartPc();
        // Preview mode (--screenshot): no history is recorded, and nothing reacts to devices arriving, the power state,
        // screen switches, idle time or the program in front, since each of those writes to a device or a file.
        if (!PreviewOnly) Sampler.Sampled += History.OnSample;
        _screen = new BaseStationScreen(Devices, DashboardSnapshot, Sampler);
        _sound = new HeadsetSound(Devices, _screen, () => Settings.HeadsetSound, on => _ui.Post(_ =>
        {
            Settings.HeadsetSound.WasOn = on;
            SettingsStore.Save(Settings);
        }, null));
        Devices.DevicesChanged += () => _ui.Post(_ => OnDevicesChanged(), null);
        if (!PreviewOnly)
            Devices.DeviceArrived += d =>
            {
                if (d is RazerHuntsmanElite) _ui.Post(_ => { _gameModeApplied = null; ForgetOwnLight(); ApplyKeyboardLook(persist: false); UpdateGameMode(); }, null);
            };
        Log.Info("startup: devices created");

        _icon = new NotifyIcon { Text = "GearTray", ContextMenuStrip = _menu, Visible = !PreviewOnly };
        UpdateIcon();
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };
        // NotifyIcon doesn't remember which balloon it showed (BalloonTipTitle is only what was assigned to it), so the
        // balloon helper keeps track of whether the last one was an alert.
        _icon.BalloonTipClicked += (_, _) => { if (_alertTab is not null) ShowSettings(null, _alertTab); };
        History.AlertRaised += (title, text, target) => _ui.Post(_ => ShowAlert(title, text, tab: target), null);
        _menu.Opening += (_, e) => { BuildMenu(); e.Cancel = false; };
        Log.Info("startup: tray icon created");

        _saveTimer.Tick += (_, _) => SaveSettingsIfPending();
        _statusTimer.Tick += (_, _) =>
        {
            if (Devices.NeedsRescan) _ = RescanAsync();
            RefreshStatus();
            ShowHeldAlerts();
            KeepBackup();
            CheckForUpdate();
            CheckForFirmware();
            LookUpHdr();
            if (Pc.Trying) Task.Run(Pc.EndStuckTrial);
        };
        _statusTimer.Start();
        _rescanTimer.Tick += async (_, _) => { _rescanTimer.Stop(); await RescanAsync(); CheckControllers(); };
        _screensTimer.Tick += (_, _) => { _screensTimer.Stop(); FollowScreens(); };
        _idleTimer.Tick += (_, _) => CheckIdle();
        if (!PreviewOnly) _idleTimer.Start();
        _lightTimer.Tick += (_, _) => { _lightTimer.Stop(); ReapplyControllerLight(); };
        if (!PreviewOnly)
        {
            _deviceWatcher = new DeviceChangeWindow(() =>
            {
                _rescanTimer.Stop();
                _rescanTimer.Start();
                if (Settings.Controller.LightCustom) { _lightTimer.Stop(); _lightTimer.Start(); }
            }, ShowSettings, OnDisplayState, () => { Log.Info("Exiting for an update"); ExitThread(); }, OnSessionEnd, OnCommand);
            _deviceWatcher.TaskbarCreated += () =>
            {
                // WinForms adds its icon back on the same message (let through above); doing it here too makes sure.
                // Any program can send this message: said at most once a minute, so it can't fill the log.
                if (Environment.TickCount64 - _taskbarLoggedAt > 60_000) Log.Info("The taskbar was restarted: tray icon added again");
                _taskbarLoggedAt = Environment.TickCount64;
                _icon.Visible = false;
                _icon.Visible = true;
                UpdateIcon();
            };
            Displays.Switched += OnScreenSwitched;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        }
        _hook.KeyEvent += (vk, scan, extended, up) =>
        {
            // Ripple: locate the key on the keyboard's LED grid (runs on the hook thread, so keep it cheap).
            if (up || Devices.Get<RazerHuntsmanElite>() is not { Connected: true } k) return;
            if (HuntsmanLayout.Locate(vk, scan, extended, k.IsIso) is var (row, col)) _effects.KeyPressed(row, col);
        };
        _games = new GameDetector();
        if (!PreviewOnly) _games.Changed += () => { ApplyProgramProfiles(force: false); UpdateGameMode(); ProfileChanged?.Invoke(); };
        Log.Info("startup: watchers registered");

        Started = StartAsync();
    }

    private async Task StartAsync()
    {
        Log.Info($"GearTray {Application.ProductVersion} started (admin rights: {Elevation.IsAdmin})");
        await RescanAsync();
        if (PreviewOnly)
        {
            // Only read the devices for the tabs: the rest below writes to devices, the registry or the history.
            RefreshStatus();
            return;
        }
        // Each on its own: whatever goes wrong with one mustn't keep the others from starting.
        Step("keyboard lighting", () => ApplyKeyboardLook(persist: false));
        Step("keys and shortcuts", ApplyInputFeatures);
        Step("tablet", ApplyTablet);
        Step("status", RefreshStatus);
        Step("base station screen", ApplyHeadsetScreen);
        Step("sound output", ApplyHeadsetSound);
        Step("controller light", ReapplyControllerLight);
        Step("HDR in games", Hdr.Start);
        Step("history", ApplyHistory);
        Step("held notifications", TakeHeldAlerts);
        if (SettingsStore.LoadProblem is string problem)
            ShowBalloon(20_000, "GearTray's settings couldn't be read", problem, ToolTipIcon.Warning);
        else if (History.UnexpectedEndAt is DateTime end && DateTime.Now - end < TimeSpan.FromMinutes(10))
            ShowBalloon(10_000, "GearTray started again",
                $"GearTray stopped unexpectedly at {end:HH:mm} and has started again. The log has the details.", ToolTipIcon.Warning);
        else if (!Elevation.IsAdmin && File.Exists(Elevation.InstalledExe))
            ShowBalloon(15_000, "GearTray is running without admin rights", Elevation.WithoutAdminNote +
                " Choose \"Restart with admin rights\" in the tray menu.", ToolTipIcon.Warning);
    }

    private static void Step(string what, Action start)
    {
        try { start(); }
        catch (Exception ex) { Log.Error($"Starting the {what}", ex); }
    }

    // ---------- notifications ----------

    /// <summary>The tab a click on the last balloon opens ("general"), or a block in it ("pc.startup"): null when it wasn't an alert.</summary>
    private string? _alertTab;
    private readonly List<(string Title, string Text, string Tab)> _heldAlerts = [];

    /// <summary>Every balloon goes through here, so the click handler knows whether the one on show is an alert.</summary>
    private void ShowBalloon(int timeout, string title, string text, ToolTipIcon icon, string? tab = null)
    {
        if (PreviewOnly) return;
        _alertTab = tab;
        _icon.ShowBalloonTip(timeout, title, text, icon);
    }

    /// <summary>
    /// Something looks wrong (from the history) or is worth doing: a notification that opens a tab when clicked, Insights
    /// unless it says another. While a game runs it waits until the game has ended. Only the title is logged (the text
    /// can name programs).
    /// </summary>
    private void ShowAlert(string title, string text, bool evenInGame = false, string tab = "insights")
    {
        if (PreviewOnly) return;
        if (!evenInGame && _games?.RunningGame() is not null)
        {
            _heldAlerts.Add((title, text, tab));
            Log.Info($"Notification held until the game ends: {title}");
            return;
        }
        ShowBalloon(15_000, title.Length <= 63 ? title : title[..62] + "…", text.Length <= 250 ? text : text[..249] + "…", ToolTipIcon.Warning, tab);
        Log.Info($"Notification: {title}");
    }

    /// <summary>After a game: what waited, as one notification.</summary>
    private void ShowHeldAlerts()
    {
        if (_heldAlerts.Count == 0 || _games?.RunningGame() is not null) return;
        var held = _heldAlerts.ToList();
        _heldAlerts.Clear();
        if (held.Count == 1) ShowAlert(held[0].Title, held[0].Text, tab: held[0].Tab);
        else ShowAlert($"{held.Count} things happened while you played", string.Join("\n", held.Select(h => h.Title)));
    }

    /// <summary>Notifications still waiting for a game to end when GearTray does (Windows shutting down after playing).</summary>
    private static string HeldAlertsFile => Path.Combine(Log.Directory, "held-notifications.json");

    private void KeepHeldAlerts()
    {
        if (_heldAlerts.Count == 0) return;
        try { SafeFile.Write(HeldAlertsFile, System.Text.Json.JsonSerializer.Serialize(_heldAlerts.Select(h => new[] { h.Title, h.Text, h.Tab }))); }
        catch (Exception ex) { Log.Warn("Notifications not shown yet couldn't be kept: " + ex.Message); }
    }

    /// <summary>At the next start: they're shown within the minute, like any that waited.</summary>
    private void TakeHeldAlerts()
    {
        if (!File.Exists(HeldAlertsFile)) return;
        var kept = System.Text.Json.JsonSerializer.Deserialize<List<string[]>>(File.ReadAllText(HeldAlertsFile)) ?? [];
        File.Delete(HeldAlertsFile);
        _heldAlerts.AddRange(kept.Where(k => k is [not null, not null, ..]).Select(k => (k[0], k[1], k is [_, _, { } tab, ..] && System.Text.RegularExpressions.Regex.IsMatch(tab, @"^[a-z]+(\.[a-z]+)?$") ? tab : "insights")));
    }

    /// <summary>The Insights tab's test button: shows one now, even in a game.</summary>
    public void TestAlert() => ShowAlert("GearTray notifications work", "This is how GearTray tells you when something looks wrong. Click it to open Insights.", evenInGame: true);

    // ---------- history ----------

    /// <summary>Start or stop recording the history, per the settings.</summary>
    public void ApplyHistory()
    {
        if (PreviewOnly) return; // the preview only reads the history folder (the Insights tab reads the files itself)
        bool on = Settings.History.Enabled;
        if (on) History.Start(); else History.Flush();
        Sampler.Use("history", on);
        if (on) RecordDevices();
    }

    /// <summary>What the sampler should read this second (called on its thread).</summary>
    private SamplerNeeds SamplerNeedsNow(bool gameRunning)
    {
        var h = Settings.History;
        bool screenStats = _screen.Running && Settings.HeadsetScreen.ShowPcStats && gameRunning;
        bool history = h.Enabled && (h.Performance || h.BusyPrograms || (gameRunning && (h.Sessions || h.FrameTimes)));
        return new SamplerNeeds(Stats: screenStats || history || _hardwareShown, Fps: gameRunning && (screenStats || history));
    }

    private void RecordDevices()
    {
        if (!Settings.History.Enabled || PreviewOnly) return;
        History.Devices(Devices.Devices.Select(d => (d.Name, d.Connected)).Append(("Xbox controller", _controllerConnected)));
    }

    // ---------- Wacom tablet ----------

    /// <summary>
    /// Gives the pen its screen and buttons from the settings; again after a display change, since the screens' places
    /// and sizes are part of it. Without "move the cursor with the pen", or with Wacom's own driver installed (two drivers
    /// would both move the cursor), the pen is left alone.
    /// </summary>
    public void ApplyTablet()
    {
        if (_pen is null) return;
        var t = Settings.Tablet;
        if (!t.DrivePen || WacomIntuos.WacomDriverInstalled)
        {
            _pen.Mapping = null;
            return;
        }
        _pen.Mapping = t.ToMapping();
    }

    /// <summary>Whether the pen moves the cursor now.</summary>
    public bool PenActive => _pen?.Mapping is not null;

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => _ui.Post(_ =>
    {
        ApplyTablet();
        if (_exiting) return;
        _screensTimer.Stop();
        _screensTimer.Start();
    }, null);

    /// <summary>The Ambient effect follows one screen: once screens came or went it's started again, to find its own or else the main one.</summary>
    private void FollowScreens()
    {
        if (!PreviewOnly) PcScreensChanged();
        if (_effects.Running && !KeyboardShouldBeDark && EffectiveKeyboard.Effect == KeyboardEffect.Ambient) ApplyKeyboardLook(persist: false);
    }

    /// <summary>"Tablet: 71% (charging)" while one is connected, else null.</summary>
    private string? TabletLine()
    {
        if (Devices.Get<WacomIntuos>() is not { Connected: true }) return null;
        var b = _tabletBattery;
        return b is null ? "Tablet: connected" : $"Tablet: {b.Percent}%{(b.Charging ? " (charging)" : "")}";
    }

    // ---------- Xbox controller ----------

    /// <summary>Sets the Xbox button light off the UI thread; returns how many controllers took it (-1: no Xbox driver).</summary>
    public Task<int> SetControllerLightAsync(XboxLedMode mode, int brightness) => Task.Run(() =>
    {
        try { return XboxGip.SetLight(mode, brightness); }
        catch (Exception ex) { Log.Error("Xbox button light", ex); return -1; }
    });

    /// <summary>Windows resets the Xbox button light on every connection, so the user's choice is put back each time.</summary>
    private void ReapplyControllerLight()
    {
        if (PreviewOnly) return;
        var c = Settings.Controller;
        if (c.LightCustom && XInput.ConnectedSlots().Any()) _ = SetControllerLightAsync(c.LightMode, c.LightBrightness);
    }

    /// <summary>Xbox controllers aren't among the USB devices GearTray scans: after a change, whether one came or went.</summary>
    private void CheckControllers()
    {
        if (_exiting || XInput.ConnectedSlots().SequenceEqual(_controllers.Select(c => c.Slot))) return;
        RefreshStatus();
        _form?.OnDevicesChanged();
    }

    // ---------- base station screen ----------

    /// <summary>Start or stop GearTray's dashboard on the Arctis base station screen, per the setting.</summary>
    public void ApplyHeadsetScreen()
    {
        if (PreviewOnly) return; // the installed GearTray may be drawing on it
        var s = Settings.HeadsetScreen;
        if (s.Dashboard)
        {
            _screen.Start();
            if (!s.WasShowing) { s.WasShowing = true; SettingsStore.Save(Settings); }
        }
        else
        {
            if (_screen.Running) _screen.Stop();
            else if (s.WasShowing) _screen.Restore(); // left over from a run that didn't exit cleanly
            if (s.WasShowing) { s.WasShowing = false; SettingsStore.Save(Settings); }
        }
    }

    /// <summary>Start or stop switching Windows' sound output with the headset, per the setting.</summary>
    public void ApplyHeadsetSound()
    {
        if (!PreviewOnly) _sound.Apply();
    }

    /// <summary>Why the last switch of the sound output didn't work, or null.</summary>
    public string? SoundProblem => _sound.Problem;

    /// <summary>Called on the screen's timer thread five times a second.</summary>
    private DashboardData DashboardSnapshot()
    {
        var s = Settings.HeadsetScreen;
        BaseStationScreen.ShiftAgainstBurnIn = s.ShiftPicture;
        var running = _games.RunningGame(); // still counts while alt-tabbed out of it
        var game = s.ShowPcStats ? running : null;
        // While the mouse sleeps its last level stays up (a sleeping mouse barely uses any), but without a charging bolt
        // (that can't be known), and only for an hour; after that a dash.
        var mouse = _mouseBattery;
        bool stale = false;
        if (mouse is not null && _mouseAsleep)
        {
            mouse = mouse with { Charging = false };
            stale = DateTime.UtcNow - _mouseBatteryAt > MouseBatteryShownAsleep;
        }
        return new DashboardData(game?.Name, game?.Started, s.ShowNowPlaying, s.ShowPcStats,
            s.ClockSeconds, s.NowPlayingSeconds, s.PcStatsSeconds, game?.Pid ?? 0, s.PingHost, s.WeatherLatitude, s.WeatherLongitude,
            mouse, Blank: ScreenIdle(s, running is not null), MouseStale: stale);
    }

    private static readonly TimeSpan MouseBatteryShownAsleep = TimeSpan.FromHours(1);

    private bool _screenBlank;
    private string _screenKeptOnBy = "";

    /// <summary>
    /// Nobody has touched the mouse or keyboard for the set minutes, no game runs (a controller doesn't count as input
    /// to Windows, so games are left alone), and nothing asks Windows to keep the display on (a video playing).
    /// </summary>
    private bool ScreenIdle(HeadsetScreenSettings s, bool gameRunning)
    {
        bool idle = false;
        if (s.OffWhenIdle && !gameRunning)
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            uint limit = (uint)Math.Clamp(s.OffWhenIdleMinutes, 1, 240) * 60_000u;
            idle = GetLastInputInfo(ref info) && unchecked((uint)Environment.TickCount - info.dwTime) > limit;
        }
        string keptOnBy = idle ? string.Join(", ", DisplayRequests.Holders().Distinct()) : "";
        if (keptOnBy.Length > 0) idle = false;
        if (keptOnBy != _screenKeptOnBy)
        {
            _screenKeptOnBy = keptOnBy;
            // Not which program: GearTray doesn't record which programs are used besides games.
            if (keptOnBy.Length > 0 && keptOnBy != "(checking)") Log.Info("Base station screen: kept on, a program keeps the display on");
        }
        if (idle != _screenBlank)
        {
            _screenBlank = idle;
            Log.Info(idle ? "Base station screen: off (nobody at the PC)" : "Base station screen: back on");
        }
        return idle;
    }

    public bool ScreenTestRunning => _screen.TestPatternShowing;

    /// <summary>
    /// Burn-in test: every pixel lit at full brightness for a minute (worn areas show up darker), then the old brightness
    /// and screen come back. Calling it again during the test ends it early.
    /// </summary>
    public async Task ScreenBurnInTestAsync()
    {
        if (_screen.TestPatternShowing) { _screen.StopTestPattern(); return; }
        if (Devices.Get<ArctisNovaProWireless>() is not { Connected: true, CanDrawScreen: true } h)
            throw new InvalidOperationException("The base station isn't connected.");
        bool startedHere = !_screen.Running;
        int brightness = await Devices.RunAsync(() => h.ReadState().OledBrightness);
        _brightnessBeforeTest = brightness;
        try
        {
            if (startedHere) _screen.Start();
            await Devices.RunAsync(() => h.SetScreenBrightness(10));
            Log.Info("Base station screen: burn-in test");
            _screen.ShowTestPattern(TimeSpan.FromSeconds(60));
            while (_screen.TestPatternShowing) await Task.Delay(250);
        }
        finally
        {
            _screen.StopTestPattern();
            if (startedHere) await _screen.Stop();
            await Devices.RunAsync(() => h.SetScreenBrightness(brightness));
            _brightnessBeforeTest = null;
        }
    }

    private int? _brightnessBeforeTest; // the burn-in test is running: exiting puts this back

    /// <summary>A pop-up on the base-station screen, if it's GearTray's and pop-ups are on.</summary>
    private void ScreenPopup(string title, string text)
    {
        if (Settings.HeadsetScreen.ShowPopups && !PreviewOnly) _screen.Popup(title, text);
    }

    private async Task RescanAsync()
    {
        try { await Devices.RescanAsync(); }
        catch (Exception ex) { Log.Error("Device scan", ex); }
    }

    private void OnDevicesChanged()
    {
        if (Devices.Get<RazerHuntsmanElite>() is not { Connected: true }) _effects.Stop();
        RefreshStatus();
        RecordDevices();
        _form?.OnDevicesChanged();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            History.Note("power", "sleep");
            // Done right here, not posted for later: Windows suspends as soon as this returns, and a frame still in the
            // queue then would leave GearTray's last picture (a frozen clock) on the OLED all night. Up to 1.5 s.
            _effects.Stop();
            var sent = Settings.HeadsetScreen.DarkWhileAsleep ? _screen.StopDark() : _screen.Stop();
            try
            {
                if (!sent.Wait(1500)) Log.Warn("Base station screen: the dark frame wasn't sent before sleep");
            }
            catch (Exception ex) { Log.Warn("Base station screen before sleep: " + ex.Message); }
            return;
        }
        if (e.Mode != PowerModes.Resume) return;
        History.Note("power", "wake");
        _ui.Post(async _ =>
        {
            await Task.Delay(5000);           // let USB devices come back after sleep
            await Devices.ReconnectAllAsync();
            _gameModeApplied = null;
            ForgetOwnLight();
            ApplyKeyboardLook(persist: false);
            UpdateGameMode();
            RefreshStatus();
            ApplyHeadsetScreen();
            ReapplyControllerLight();
        }, null);
    }

    /// <summary>
    /// Windows is shutting down, restarting or signing out. It ends GearTray without the normal exit, so the history is
    /// saved here: written out when Windows asks, and finished (the minute, any game session) once it's certain. Then the
    /// devices: the base station stays powered while the PC is off, and GearTray's last picture (a clock that stands still)
    /// would stay on its OLED. Windows allows a few seconds for this.
    /// </summary>
    private void OnSessionEnd(bool final)
    {
        if (!final) { History.Flush(); return; }
        Log.Info("Windows is ending the session: saving the history");
        Sampler.Use("history", false);
        History.SessionEnding();
        KeepHeldAlerts();
        SaveSettingsIfPending();
        try
        {
            if (!(Settings.HeadsetScreen.DarkWhileAsleep ? _screen.StopDark() : _screen.Stop()).Wait(1500))
                Log.Warn("Base station screen: it wasn't changed before Windows ended the session");
        }
        catch (Exception ex) { Log.Warn("Base station screen at the end of the session: " + ex.Message); }
        RestoreProfileDevices();
    }

    private KeepScreenNotice? _keepScreen;

    /// <summary>A screen key turned off every screen that was on (on the switching thread): ask on the new ones whether to keep them.</summary>
    private void OnScreenSwitched(IReadOnlyList<Displays.Monitor> now, IReadOnlyList<Displays.Monitor> before)
    {
        // Input from here on keeps the new screen. The switch itself took a second or two, so the key's own release
        // is already behind us.
        uint since = unchecked((uint)Environment.TickCount);
        _ui.Post(async _ =>
        {
            // A second key pressed in the dark: the way back is to the screens before the first one (see WayBack). That
            // key press itself "kept" the first, so it counts for a while after that (the switch it asks for takes some
            // seconds), but not once somebody has gone on working on that screen.
            var asked = _askedBefore is { } a && (a.Notice.KeptAt is not long kept || Environment.TickCount64 - kept < 15_000)
                                              && Environment.TickCount64 - a.At < 30_000 ? a.Screens : null;
            var back = Displays.WayBack(now, before, asked);
            _askedBefore = null;
            _keepScreen?.Finish(); // this switch is the one that counts
            if (back is null) return;
            await Task.Delay(800); // let Windows finish moving the desktop, so the notice lands on the new screen
            ShowKeepScreen(back, since);
        }, null);
    }

    private (IReadOnlyList<Displays.Monitor> Screens, long At, KeepScreenNotice Notice)? _askedBefore;

    private void ShowKeepScreen(IReadOnlyList<Displays.Monitor> before, uint since)
    {
        _keepScreen?.Finish(); // pressed again while asking: this switch is the one that counts
        // Restore falls back to every screen if the old set can't be shown, so nobody is left looking at a dark one.
        var notice = new KeepScreenNotice(Displays.Describe(before), since, () => MacroPlayer.SwitchBack(() =>
        {
            if (!Displays.Restore(before)) Log.Warn("Switching the screen back didn't work");
        }));
        notice.FormClosed += (_, _) => { if (_keepScreen == notice) _keepScreen = null; };
        _keepScreen = notice;
        _askedBefore = (before, Environment.TickCount64, notice);
        notice.ShowOnPrimary();
    }

    private void OnDisplayState(bool on)
    {
        if (on == _displayOn) return;
        _displayOn = on;
        Log.Info($"Displays {(on ? "on" : "off")}");
        History.Note("power", on ? "displays on" : "displays off");
        if (Settings.KeyboardFeatures.LightsOffWhenDisplayOff) ApplyKeyboardLook(persist: false);
    }

    private void CheckIdle()
    {
        int minutes = Settings.KeyboardFeatures.LightsOffIdleMinutes;
        bool idle = false;
        if (minutes > 0)
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (GetLastInputInfo(ref info)) idle = unchecked((uint)Environment.TickCount - info.dwTime) > minutes * 60_000u;
        }
        if (idle == _idle) return;
        _idle = idle;
        ApplyKeyboardLook(persist: false);
    }

    // ---------- keyboard: lighting ----------

    public string EffectStatus => _effects.Running ? _effects.Status : "not running";

    private bool KeyboardShouldBeDark =>
        Settings.LightsOff
        || (Settings.KeyboardFeatures.LightsOffWhenDisplayOff && !_displayOn)
        || (Settings.KeyboardFeatures.LightsOffIdleMinutes > 0 && _idle);

    /// <summary>The keyboard look in force: the active program profile's, or the normal one.</summary>
    private KeyboardLightingSettings EffectiveKeyboard => ActiveProfile?.KeyboardLighting ?? Settings.Keyboard;

    /// <summary>
    /// Put the right look on the keyboard: dark (lights-off / screen off / idle), a software effect, or a hardware effect.
    /// persist = also store a hardware effect in the keyboard (user changes); false for automatic re-applies.
    /// </summary>
    public async void ApplyKeyboardLook(bool persist)
    {
        if (PreviewOnly) return;
        if (Devices.Get<RazerHuntsmanElite>() is not { Connected: true } kb) { _effects.Stop(); return; }
        bool dark = KeyboardShouldBeDark;
        var cfg = EffectiveKeyboard;
        if (!cfg.Configured)
        {
            // Never set up in GearTray: the keyboard shows its own effect, which it can't report, so GearTray couldn't put
            // it back. "Lights off" then only turns the brightness down, and up again to what the keyboard has saved.
            _effects.Stop();
            _hook.WantKeyEvents = false;
            if (_ownLightDark == dark) return;
            _ownLightDark = dark;
            if (Settings.KeyboardTurnedDown != dark) { Settings.KeyboardTurnedDown = dark; SettingsStore.Save(Settings); }
            Log.Info($"Keyboard lighting: the keyboard's own, {(dark ? "turned down" : "back up")}");
            try { await Devices.RunAsync(() => kb.SetBrightness(dark ? 0 : kb.GetBrightness(), persist: false)); }
            catch (Exception ex) { _ownLightDark = null; Log.Error("Keyboard brightness", ex); }
            return;
        }
        _ownLightDark = false;
        Settings.KeyboardTurnedDown = false; // saved along with whatever is saved next
        var look = dark ? new KeyboardLighting(KeyboardEffect.Off, Color.Black, 0) : cfg.ToLighting();
        bool softwareRipple = look.Effect == KeyboardEffect.Ripple && !kb.HardwareRipple;
        _hook.WantKeyEvents = softwareRipple;
        if (look.Effect == KeyboardEffect.Ripple && kb.HardwareRipple)
        {
            _effects.Stop();
            bool keep = persist && ActiveProfile is null;
            Log.Info($"Keyboard lighting: the keyboard's own ripple{(keep ? ", saved in the keyboard" : "")}");
            try { await Devices.RunAsync(() => kb.ApplyHardwareRipple(look.Color, look.Brightness, keep)); }
            catch (Exception ex) { Log.Error("Keyboard ripple", ex); }
            return;
        }
        if (look.Effect == KeyboardEffect.Custom)
        {
            // Per-key colors: one frame, kept by the keyboard until something else is sent.
            _effects.Stop();
            Log.Info("Keyboard lighting: per-key colors");
            var frame = Scale(cfg.CustomFrame(), look.Brightness);
            try { await Devices.RunAsync(() => kb.SendFrame(frame)); }
            catch (Exception ex) { Log.Error("Keyboard per-key colors", ex); }
            return;
        }
        if (look.IsSoftware)
        {
            _effects.Start(look, cfg.ToAmbient(), cfg);
            return;
        }
        _effects.Stop();
        bool store = persist && ActiveProfile is null && (!dark || Settings.LightsOff);
        Log.Info($"Keyboard lighting: {look.Effect}" + (look.Effect == KeyboardEffect.Off ? "" : $", {look.Brightness}%") + (store ? ", saved in the keyboard" : ""));
        try { await Devices.RunAsync(() => kb.Apply(look, store)); }
        catch (Exception ex) { Log.Error("Keyboard lighting", ex); }
    }

    /// <summary>Whether GearTray has turned down the light of a keyboard that was never set up in it (null: not known).</summary>
    private bool? _ownLightDark;

    /// <summary>The keyboard was replugged or slept: a light that was turned down may be back.</summary>
    private void ForgetOwnLight() { if (_ownLightDark == true) _ownLightDark = null; }

    /// <summary>Show a per-key picture right away without saving it (the per-key painter's live preview).</summary>
    public async void PreviewKeyboardFrame(byte[] frame, int brightness)
    {
        if (PreviewOnly) return;
        if (Devices.Get<RazerHuntsmanElite>() is not { Connected: true } kb) return;
        _effects.Stop();
        _hook.WantKeyEvents = false;
        var scaled = Scale(frame, brightness);
        try { await Devices.RunAsync(() => kb.SendFrame(scaled)); }
        catch (Exception ex) { Log.Warn("Per-key preview: " + ex.Message); }
    }

    private static byte[] Scale(byte[] frame, int brightness)
    {
        double k = Math.Clamp(brightness, 0, 100) / 100.0;
        return frame.Select(b => (byte)Math.Round(b * k)).ToArray();
    }

    // ---------- keyboard: game mode, remaps, macros ----------

    public string? CurrentGame => _games.CurrentGame;
    public string? CurrentProgram => _games.CurrentProgram;

    public bool GameModeActive =>
        ActiveProfile?.GameMode
        ?? (Settings.KeyboardFeatures.GameModeManual || (Settings.KeyboardFeatures.GameModeAuto && _games.CurrentGame is not null));

    /// <summary>Push game-detection lists, blocked shortcuts, remaps and macros to the detector and the keyboard hook,
    /// and Windows' shortcut settings to Windows.</summary>
    public void ApplyInputFeatures()
    {
        if (PreviewOnly) return; // the keyboard hook and Windows' shortcut settings belong to the installed GearTray
        var f = Settings.KeyboardFeatures;
        _games.Configure(f.ExtraGames, f.IgnoredApps);
        UpdateGameMode();
        var off = ShortcutCatalog.Windows.Where(e => e.Setting is not null)
            .ToDictionary(e => e.Setting!, e => f.BlockShortcuts && f.Choice(e).Off);
        _ = Task.Run(() =>
        {
            try { WindowsShortcutSettings.Apply(id => off.GetValueOrDefault(id)); }
            catch (Exception ex) { Log.Error("Windows shortcut settings", ex); }
        });
    }

    // ---------- shortcuts ----------

    /// <summary>A game is in front or game mode is on: the "Off in games" column counts.</summary>
    public bool Gaming => GameModeActive || _games.CurrentGame is not null;

    /// <summary>The Shortcuts list with the user's choices.</summary>
    internal List<ShortcutRow> ShortcutRows()
    {
        var f = Settings.KeyboardFeatures;
        return ShortcutCatalog.Windows.Select(e => new ShortcutRow(e, f.Choice(e))).ToList();
    }

    private ShortcutRules? CurrentShortcutRules()
    {
        if (!Settings.KeyboardFeatures.BlockShortcuts) return null;
        bool gaming = Gaming;
        return ShortcutCatalog.Compile(ShortcutRows().Select(r => (r.Entry, gaming ? r.Choice.OffInGames : r.Choice.Off)).ToList());
    }

    /// <summary>Send every key press to the macro editor (and nowhere else) until StopMacroRecording.</summary>
    public void StartMacroRecording(Action<int, bool> onKey) => _hook.StartRecording(onKey);
    public void StopMacroRecording() => _hook.StopRecording();

    /// <summary>Key presses for effects that react to typing (raised on the hook thread).</summary>
    public KeyboardHook Hook => _hook;

    private void UpdateGameMode()
    {
        if (PreviewOnly) return;
        var f = Settings.KeyboardFeatures;
        bool on = GameModeActive;
        _hook.Configure(CurrentShortcutRules(), f.Remaps, f.Macros);
        if (_gameModeShown is bool shown && shown != on) ScreenPopup("Game mode", on ? "On" : "Off");
        _gameModeShown = on;
        if (_gameModeApplied == on) return;
        _gameModeApplied = on;
        Log.Info($"Game mode {(on ? "on" : "off")}{(_games.CurrentGame is string g && f.GameModeAuto ? $" ({g} in front)" : "")}");
        if (Devices.Get<RazerHuntsmanElite>() is { Connected: true } kb)
            _ = Devices.RunAsync(() =>
            {
                try { kb.SetGameMode(on); } // the keyboard's game-mode light
                catch (Exception ex) { Log.Warn("Keyboard game-mode light: " + ex.Message); }
            });
        GameModeChanged?.Invoke();
    }

    // ---------- program profiles ----------

    /// <summary>The program profile whose program is in front, or null.</summary>
    public ProgramProfile? ActiveProfile { get; private set; }

    /// <summary>Switch to the profile matching the program in front (or back to normal). force = re-apply even if unchanged.</summary>
    public async void ApplyProgramProfiles(bool force)
    {
        if (PreviewOnly) return;
        string? program = _games.CurrentProgram;
        var next = program is null ? null : Settings.ProgramProfiles.FirstOrDefault(p =>
            p.Enabled && p.Programs.Any(x => x.Equals(program, StringComparison.OrdinalIgnoreCase)));
        if (next == ActiveProfile && !force) return;
        var previous = ActiveProfile;
        ActiveProfile = next;
        if (next != previous)
        {
            // Off: not which program came to the front (it may not be a game, and only games are recorded).
            Log.Info(next is null ? "Program profile off" : $"Program profile “{next.Name}” on ({program})");
            ScreenPopup("Profile", next?.Name ?? "Normal");
        }

        // Keyboard look and game mode follow ActiveProfile through EffectiveKeyboard / GameModeActive.
        if (next?.KeyboardLighting is not null || previous?.KeyboardLighting is not null || force) ApplyKeyboardLook(persist: false);
        UpdateGameMode();

        if (next?.MouseProfile is not null || previous?.MouseProfile is not null) await SwitchMouseProfileAsync();

        // Headset EQ preset: same idea.
        if (Devices.Get<ArctisNovaProWireless>() is { Connected: true } headset && (next?.HeadsetEqPreset is not null || previous?.HeadsetEqPreset is not null))
        {
            try
            {
                int? target = next?.HeadsetEqPreset;
                await Devices.RunAsync(() =>
                {
                    var have = headset.ReadState();
                    var want = have.Clone();
                    bool save = false; // live only: not written to the base station's memory each switch
                    // Another preset than the program's: chosen by hand meanwhile, so that's the one to keep.
                    if (_eqBefore is not null && have.EqPreset != _eqSet) _eqBefore = null;
                    if (target is int t)
                    {
                        if (_eqBefore is null) { _eqBefore = have.EqPreset; _savesBefore = headset.Saves; }
                        want.EqPreset = _eqSet = t;
                    }
                    else if (_eqBefore is int back)
                    {
                        want.EqPreset = back;
                        _eqBefore = null;
                        // Something else was changed and saved meanwhile, and with it the program's preset: save the old one again.
                        save = headset.Saves != _savesBefore;
                    }
                    headset.ApplyState(want, have, save);
                });
            }
            catch (Exception ex) { Log.Warn("Headset EQ switch: " + ex.Message); }
        }
        ProfileChanged?.Invoke();
    }

    private int _savesBefore;           // the headset's save count when a program's EQ came on
    private int _eqSet;                 // that EQ
    private bool _mouseProfileWaits;    // the mouse didn't take the switch (asleep, unplugged): tried again once it answers

    /// <summary>
    /// The mouse's onboard profile: the active program profile's (the one in use before is remembered), or back to the one
    /// before. After playing with a controller the mouse is asleep, so this is tried again when it next answers.
    /// </summary>
    private async Task SwitchMouseProfileAsync()
    {
        int? target = ActiveProfile?.MouseProfile;
        // Nothing to put back, unless a switch is still on its way: left before it ran, this has to be queued behind it.
        if (target is null && _mouseProfileBefore is null && !_mouseProfileWaits) return;
        _mouseProfileWaits = true;
        if (Devices.Get<RogOmniMouse>() is not { Connected: true } mouse) return;
        try
        {
            await Devices.RunAsync(() =>
            {
                if (target is int t)
                {
                    _mouseProfileBefore ??= _mouseHome ?? mouse.GetProfile();
                    mouse.SwitchProfile(t);
                }
                else if (_mouseProfileBefore is int back)
                {
                    mouse.SwitchProfile(back);
                    _mouseProfileBefore = null;
                }
            });
            _mouseProfileWaits = false;
        }
        catch (Exception ex)
        {
            _mouseProfileWaits = true; // an earlier switch that went through may have cleared it meanwhile
            Log.Warn($"Mouse profile switch: {ex.Message} Trying again when the mouse answers.");
        }
    }

    // ---------- status ----------

    public void RefreshSoon() => RefreshStatus();

    private async void RefreshStatus()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var mouse = Devices.Get<RogOmniMouse>();
            var headset = Devices.Get<ArctisNovaProWireless>();
            var tablet = Devices.Get<WacomIntuos>();
            var (mb, hs, tb) = await Devices.RunAsync(() =>
            {
                BatteryInfo? m = null; HeadsetState? h = null;
                if (mouse is { Connected: true })
                    try { m = mouse.ReadBattery(); } catch (Exception ex) { Log.Warn("Mouse battery: " + ex.Message); }
                if (headset is { Connected: true })
                    try { h = headset.ReadStatus(); } catch (Exception ex) { Log.Warn("Headset status: " + ex.Message); }
                // The tablet's battery is the last one it sent (no I/O here).
                var t = tablet is { Connected: true } ? tablet.ReadBattery() : null;
                return (m, h, t);
            });
            _tabletBattery = tb;

            if (mouse is not { Connected: true }) { _mouseBattery = null; _mouseAsleep = false; }
            else if (mb is null) _mouseAsleep = true;   // keep the last known level while it sleeps
            else { _mouseBattery = mb; _mouseAsleep = false; _mouseBatteryAt = DateTime.UtcNow; }
            _headset = headset is { Connected: true } ? hs : null;

            _controllers = XInput.ConnectedSlots().Select(s => (s, XInput.GetBattery(s))).ToList();
            _controllerConnected = _controllers.Count > 0;
            if (_controllerShown is bool wasConnected && wasConnected != _controllerConnected)
                ScreenPopup("Controller", _controllerConnected ? "Connected" : "Disconnected");
            _controllerShown = _controllerConnected;
            if (!PreviewOnly)
            {
                History.Battery("Mouse", _mouseAsleep ? null : _mouseBattery);
                History.Battery("Headset", HeadsetBattery);
                if (_headset?.SpareBatteryPercent is int spare) History.Battery("Spare headset battery", new BatteryInfo(spare, false));
                foreach (var (s, b) in _controllers)
                    History.Battery(ControllerName(s), b is { Wireless: true } ? new BatteryInfo(b.ApproxPercent, false) : null);
                History.Battery("Tablet", _tabletBattery);
            }
            RecordDevices();
            UpdateIcon();
            CheckLowBattery();
            UpdateMouseBatteryLight();
            if (_mouseProfileWaits && mb is not null && !PreviewOnly) _ = SwitchMouseProfileAsync();
            if (_mouseHome is not null && mb is not null) BringMouseHome();
        }
        catch (Exception ex) { Log.Error("Status refresh", ex); }
        finally { _refreshing = false; }
    }

    /// <summary>
    /// "Only when the battery is low" mouse lighting: dark normally, breathing warning color when low, and (if chosen)
    /// a steady color once it has charged to the chosen level while still on the cable.
    /// </summary>
    private async void UpdateMouseBatteryLight()
    {
        var cfg = Settings.MouseBatteryLight;
        if (!cfg.Enabled || _mouseAsleep || PreviewOnly) return;
        if (Devices.Get<RogOmniMouse>() is not { Connected: true, HasLighting: true } m) return;
        var b = _mouseBattery;
        var want = b is { Charging: false } && !m.Wired && b.Percent < cfg.Threshold ? MouseBatteryLook.Low
            : cfg.ChargedEnabled && b is not null && (b.Charging || m.Wired) && b.Percent >= cfg.ChargedThreshold ? MouseBatteryLook.Charged
            : MouseBatteryLook.Dark;
        if (want == MouseBatteryLook.Dark && _mouseLook == MouseBatteryLook.Dark) return;
        var look = want switch
        {
            MouseBatteryLook.Low => new MouseLighting(MouseLightMode.Breathing, ColorUtil.Parse(cfg.Color), 100),
            MouseBatteryLook.Charged => new MouseLighting(MouseLightMode.Static, ColorUtil.Parse(cfg.ChargedColor), 100),
            _ => new MouseLighting(MouseLightMode.Off, Color.Black, 0),
        };
        try
        {
            // Re-sent every minute while lit (live only, nothing stored), so it survives the mouse waking up.
            await Devices.RunAsync(() => m.ApplyLighting(look, persist: false));
            if (want != _mouseLook)
                Log.Info(want switch
                {
                    MouseBatteryLook.Low => "Mouse battery low: wheel light on",
                    MouseBatteryLook.Charged => $"Mouse charged to {b!.Percent}%: wheel light on",
                    _ => "Mouse battery fine: wheel light off",
                });
            _mouseLook = want;
        }
        catch (Exception ex) { Log.Warn("Mouse battery light: " + ex.Message); }
    }

    private BatteryInfo? HeadsetBattery =>
        _headset is { HeadsetOnline: true, BatteryPercent: int p } ? new BatteryInfo(p, _headset.Charging) : null;

    /// <summary>
    /// The emptiest wireless controller's battery as an approximate percentage (XInput only knows four steps), for the
    /// tray icon.
    /// </summary>
    private BatteryInfo? ControllerBattery =>
        _controllers.Where(c => c.Battery is { Wireless: true }).Select(c => new BatteryInfo(c.Battery!.ApproxPercent, false))
            .MinBy(b => b.Percent);

    /// <summary>"Controller" for the first one (slot 0, as before), "Controller 2" … for the others.</summary>
    private static string ControllerName(int slot) => slot == 0 ? "Controller" : $"Controller {slot + 1}";

    public void UpdateIcon()
    {
        BatteryInfo? shown = Settings.TrayBattery switch
        {
            TrayBatterySource.Mouse => _mouseBattery,
            TrayBatterySource.Headset => HeadsetBattery,
            TrayBatterySource.Controller => ControllerBattery,
            _ => new[]
                {
                    Shown("mouse") ? _mouseBattery : null,
                    Shown("headset") ? HeadsetBattery : null,
                    Shown("controller") ? ControllerBattery : null,
                }.Where(b => b is not null).MinBy(b => b!.Percent),
        };
        var icon = IconRenderer.Render(shown?.Percent, shown?.Charging ?? false);
        _icon.Icon = icon;
        _currentIcon?.Dispose();
        _currentIcon = icon;
        var lines = new List<string> { "GearTray" };
        if (Shown("mouse")) lines.Add(MouseLine());
        if (Shown("headset")) lines.Add(HeadsetLine());
        if (Shown("controller") && _controllerConnected) lines.Add(ControllerLine());
        if (Shown("tablet") && TabletLine() is { } tablet) lines.Add(tablet);
        string tip = string.Join("\n", lines);
        _icon.Text = tip.Length > 127 ? tip[..127] : tip;
    }

    /// <summary>Whether a device tab (or "tab.section") is shown, i.e. not hidden by the user.</summary>
    private bool Shown(string tab, string? section = null) =>
        !Settings.IsHidden($"tab.{tab}") && (section is null || !Settings.IsHidden($"{tab}.{section}"));

    /// <summary>One line for all controllers: "Controller: battery low", or "Controllers: 1 battery low · 2 by cable".</summary>
    private string ControllerLine()
    {
        static string State(PadBattery? b) => b is { Wireless: true } ? $"battery {b.Level.ToString().ToLowerInvariant()}" : "by cable";
        if (_controllers.Count == 1)
            return _controllers[0].Battery is { Wireless: true } ? $"Controller: {State(_controllers[0].Battery)}" : "Controller: connected by cable";
        return "Controllers: " + string.Join(" · ", _controllers.Select(c => $"{c.Slot + 1} {State(c.Battery)}"));
    }

    private string MouseLine()
    {
        var m = Devices.Get<RogOmniMouse>();
        if (m is not { Connected: true }) return "Mouse: not connected";
        if (_mouseBattery is null) return _mouseAsleep ? "Mouse: asleep" : "Mouse: battery unknown";
        if (_mouseAsleep)
        {
            var age = DateTime.UtcNow - _mouseBatteryAt;
            string ago = age.TotalHours >= 1 ? $"{(int)age.TotalHours} h" : $"{Math.Max(1, (int)age.TotalMinutes)} min";
            return $"Mouse: asleep, {_mouseBattery.Percent}% {ago} ago";
        }
        return $"Mouse: {_mouseBattery.Percent}%{(_mouseBattery.Charging ? " (charging)" : "")}";
    }

    private string HeadsetLine()
    {
        var h = Devices.Get<ArctisNovaProWireless>();
        if (h is not { Connected: true }) return "Headset: base station not connected";
        if (_headset is null) return "Headset: no answer";
        string spare = _headset.SpareBatteryPercent is int s ? $" · spare {s}%" : "";
        return _headset.HeadsetOnline
            ? $"Headset: {_headset.BatteryPercent}%{(_headset.Charging ? " (charging)" : "")}{spare}"
            : $"Headset: off{spare}";
    }

    private string KeyboardLine()
    {
        var k = Devices.Get<RazerHuntsmanElite>();
        return k switch
        {
            { Connected: true } => "Keyboard: ready" + (GameModeActive ? " · game mode on" : ""),
            { Problem: not null } => "Keyboard: " + k.Problem,
            _ => "Keyboard: not connected",
        };
    }

    private void CheckLowBattery()
    {
        if (!Settings.LowBatteryNotifications) return;
        int limit = Settings.LowBatteryPercent;
        Check(_mouseBattery, ref _mouseLowShown, "Mouse", "Charge it soon.");
        string swap = _headset?.SpareBatteryPercent is int s ? $"Swap in the spare battery from the base station ({s}%)." : "Charge it soon.";
        Check(HeadsetBattery, ref _headsetLowShown, "Headset", swap);

        if (Settings.Controller.LowBatteryNotification)
        {
            _controllerLowShown.RemoveWhere(s => !_controllers.Any(c => c.Slot == s)); // gone: warn again next time
            foreach (var (slot, b) in _controllers)
            {
                if (b is not { Wireless: true } pad) continue;
                bool low = pad.Level is PadBatteryLevel.Low or PadBatteryLevel.Empty;
                if (!low) _controllerLowShown.Remove(slot);
                else if (_controllerLowShown.Add(slot))
                {
                    string which = _controllers.Count > 1 ? $"Xbox controller {slot + 1}" : "The Xbox controller";
                    ShowBalloon(10_000, "Controller battery low", $"{which}'s battery is {pad.Level.ToString().ToLowerInvariant()}. Charge it or swap the batteries soon.", ToolTipIcon.Warning);
                }
            }
        }

        void Check(BatteryInfo? b, ref bool shown, string what, string advice)
        {
            if (b is null) return;
            if (b.Charging || b.Percent >= limit + 5) { shown = false; return; }
            if (b.Percent < limit && !shown)
            {
                shown = true;
                ShowBalloon(10_000, $"{what} battery low", $"{what} battery is at {b.Percent}%. {advice}", ToolTipIcon.Warning);
            }
        }
    }

    // ---------- menu ----------

    private void BuildMenu()
    {
        _menu.Items.Clear();
        if (Shown("mouse")) Info(MouseLine());
        if (Shown("headset")) Info(HeadsetLine());
        if (Shown("keyboard")) Info(KeyboardLine());
        if (Shown("controller") && _controllerConnected) Info(ControllerLine());
        if (Shown("tablet") && TabletLine() is { } tablet) Info(tablet);
        if (ActiveProfile is { } profile) Info($"Program profile: {profile.Name}");
        _menu.Items.Add(new ToolStripSeparator());

        if (Shown("headset", "noise") && Devices.Get<ArctisNovaProWireless>() is { Connected: true } && _headset is not null)
        {
            var noise = new ToolStripMenuItem("Noise control");
            foreach (var (mode, label) in new[] { (NoiseMode.NoiseCancelling, "Noise cancelling"), (NoiseMode.Transparency, "Transparency"), (NoiseMode.Off, "Off") })
            {
                var item = new ToolStripMenuItem(label) { Checked = _headset.Noise == mode };
                item.Click += async (_, _) => await SetNoiseAsync(mode);
                noise.DropDownItems.Add(item);
            }
            _menu.Items.Add(noise);
        }

        var f = Settings.KeyboardFeatures;
        if (Shown("keyboard", "gamemode"))
        {
            var game = new ToolStripMenuItem("Game mode") { Checked = f.GameModeManual };
            if (f.GameModeAuto) game.Text += " (also turns on by itself in games)";
            game.Click += (_, _) =>
            {
                f.GameModeManual = !f.GameModeManual;
                SaveSettings();
                UpdateGameMode();
                _form?.OnDevicesChanged();
            };
            _menu.Items.Add(game);
        }

        AddHdrToMenu();

        if (!Elevation.IsAdmin)
        {
            Info("Running without admin rights: some parts are off");
            _menu.Items.Add("Restart with admin rights", null, (_, _) => RestartElevated());
        }

        if (Shown("keyboard", "lighting") || Shown("mouse", "lighting"))
        {
            var lights = new ToolStripMenuItem("Keyboard and mouse lights off") { Checked = Settings.LightsOff };
            lights.Click += async (_, _) => await SetLightsOffAsync(!Settings.LightsOff);
            _menu.Items.Add(lights);
        }

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
        _menu.Items.Add("Exit", null, (_, _) => ExitThread());

        void Info(string text) => _menu.Items.Add(new ToolStripMenuItem(text) { Enabled = false });
    }

    private async Task SetNoiseAsync(NoiseMode mode)
    {
        if (Devices.Get<ArctisNovaProWireless>() is not { Connected: true } h) return;
        await Do(() =>
        {
            var have = h.ReadState();
            var want = have.Clone();
            want.Noise = mode;
            h.ApplyState(want, have);
        });
        RefreshStatus();
        _form?.OnDevicesChanged();
    }

    public async Task SetLightsOffAsync(bool off)
    {
        var mouse = Devices.Get<RogOmniMouse>();
        var mouseBefore = Settings.MouseLightingBeforeOff?.ToLighting();
        MouseLighting? saved = null;
        bool ok = await Do(() =>
        {
            if (mouse is not { Connected: true, HasLighting: true } || Settings.MouseBatteryLight.Enabled) return;
            try
            {
                if (off)
                {
                    var current = mouse.ReadCurrentLighting();
                    if (current.Mode != MouseLightMode.Off) saved = current;
                    mouse.ApplyLighting(new MouseLighting(MouseLightMode.Off, Color.Black, 0), persist: true);
                }
                else if (mouseBefore is not null)
                {
                    mouse.ApplyLighting(mouseBefore, persist: true);
                }
            }
            // The keyboard's lights change all the same.
            catch (Exception ex) { Log.Warn(ex is MouseAsleepException ? "Mouse asleep; its lighting was not changed" : $"The mouse's lighting was not changed: {ex.Message}"); }
        });
        if (!ok) return;
        if (saved is not null) Settings.MouseLightingBeforeOff = MouseLightingSettings.From(saved);
        Settings.LightsOff = off;
        SaveSettings();
        ApplyKeyboardLook(persist: true);
        _form?.OnDevicesChanged();
    }

    private async Task<bool> Do(Action action)
    {
        try { await Devices.RunAsync(action); return true; }
        catch (Exception ex)
        {
            Log.Error("Action failed", ex);
            ShowBalloon(5000, "GearTray", ex.Message, ToolTipIcon.Error);
            return false;
        }
    }

    // ---------- windows, settings, elevation ----------

    public void ShowSettings() => ShowSettings(null, null);

    private void ShowSettings(Rectangle? bounds, string? tabKey)
    {
        if (_form is { IsDisposed: false })
        {
            if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
            if (tabKey is not null) _form.SelectTab(tabKey);
            _form.Activate();
            return;
        }
        _form = new SettingsForm(this, tabKey);
        if (bounds is { } b)
        {
            _form.StartPosition = FormStartPosition.Manual;
            _form.Bounds = b;
        }
        _form.FormClosed += (_, _) => _form = null;
        _form.Show();
        _form.Activate();
    }

    /// <summary>
    /// Switch between the light and the dark look, and remember it. An open settings window is rebuilt in the new look,
    /// in the same place and on the same tab (after the click that asked for it has been handled).
    /// </summary>
    public void SetDarkMode(bool dark)
    {
        if (dark == Theme.Dark && Settings.DarkMode == dark) return;
        Settings.DarkMode = dark;
        SaveSettings();
        Theme.Set(dark);
        if (_form is not { IsDisposed: false } old) return;
        var bounds = old.WindowState == FormWindowState.Normal ? old.Bounds : old.RestoreBounds;
        string? tab = old.SelectedTabKey;
        old.BeginInvoke(() =>
        {
            old.Close();
            ShowSettings(bounds, tab);
        });
    }

    public void SaveSettings()
    {
        if (PreviewOnly) return; // the settings file belongs to the installed GearTray
        _saveTimer.Stop();        // this writes everything, including a change still waiting
        SettingsStore.Save(Settings);
        BackupSoon();
        UpdateIcon();
    }

    /// <summary>
    /// For sliders and typed text: the setting has already changed in memory; the file is written (and the icon redrawn)
    /// once the changes pause for half a second, not on every step or key.
    /// </summary>
    public void SaveSettingsSoon()
    {
        if (PreviewOnly) return;
        if (_exiting) { SaveSettings(); return; }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Write a change SaveSettingsSoon is still waiting to write (the settings window closed, GearTray exits).</summary>
    public void SaveSettingsIfPending()
    {
        if (_saveTimer.Enabled) SaveSettings();
    }

    /// <summary>
    /// --export-settings and --import-settings from the command line: what the General tab's buttons do, without the
    /// window (for scripts and tests). Windows only lets a command line with the same rights or more reach this.
    /// </summary>
    private int OnCommand(int command, string path)
    {
        switch (command)
        {
            case DeviceChangeWindow.CommandExportSettings:
                try
                {
                    SaveSettingsIfPending();
                    SafeFile.Write(path, Backups.Compose(Settings, KnownDevices), durable: true, shared: true);
                    Log.Info($"Settings exported to {path} (from the command line)");
                    return DeviceChangeWindow.Done;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    Log.Warn($"Settings export to {path} (from the command line): {ex.Message}");
                    return DeviceChangeWindow.FileProblem;
                }
            case DeviceChangeWindow.CommandImportSettings:
                AppSettings imported;
                try { imported = SettingsStore.Import<AppSettings>(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    Log.Warn($"Settings import from {path} (from the command line): {ex.Message}");
                    return DeviceChangeWindow.FileProblem;
                }
                catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
                {
                    Log.Warn($"Settings import from {path} (from the command line): it isn't a GearTray settings file");
                    return DeviceChangeWindow.NotSettings;
                }
                Log.Info($"Settings to import from {path} (from the command line)");
                // A file from before the backups says nothing about the second folder; one with that part may say "none".
                if (!Backups.KnowsFolder(path)) imported.Backup.Folder = Settings.Backup.Folder;
                RestartWithSettings(imported);
                return DeviceChangeWindow.Done;
            case DeviceChangeWindow.CommandWriteStatus:
                try
                {
                    SafeFile.Write(StatusFile, System.Text.Json.JsonSerializer.Serialize(Status(), StatusJson));
                    return Log.Directory == Elevation.DataDir ? DeviceChangeWindow.StatusInDataFolder : DeviceChangeWindow.StatusInUserFolder;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warn("status.json: " + ex.Message);
                    return DeviceChangeWindow.FileProblem;
                }
            default:
                return DeviceChangeWindow.UnknownCommand;
        }
    }

    /// <summary>
    /// --status writes here: next to the settings, in GearTray's own folder (only it writes there, your programs may
    /// read it). A fixed place, so a command line without admin rights can ask for it without naming a path.
    /// </summary>
    public static string StatusFile => Path.Combine(Log.Directory, "status.json");
    private static readonly System.Text.Json.JsonSerializerOptions StatusJson = new() { WriteIndented = true };

    /// <summary>What GearTray knows right now, from what it already has: nothing here reads a device.</summary>
    private StatusReport Status()
    {
        var devices = new List<StatusDevice>();
        foreach (var d in Devices.Devices)
        {
            BatteryInfo? battery = d switch
            {
                RogOmniMouse => _mouseBattery,
                ArctisNovaProWireless => HeadsetBattery,
                WacomIntuos => _tabletBattery,
                _ => null,
            };
            string? note = d switch
            {
                RogOmniMouse when _mouseAsleep => "asleep: the battery is the last reading",
                ArctisNovaProWireless when _headset?.SpareBatteryPercent is int spare => $"spare battery {spare}%",
                _ => null,
            };
            devices.Add(d.Connected
                ? new StatusDevice(d.Name, d.Kind.ToString(), true, d.Detail, d.Problem, battery?.Percent, battery?.Charging, note)
                : new StatusDevice(d.Name, d.Kind.ToString(), false, null, d.Problem, null, null, null));
        }
        foreach (var (slot, battery) in _controllers)
        {
            bool wireless = battery is { Wireless: true };
            devices.Add(new StatusDevice(ControllerName(slot), "Controller", true, wireless ? "wireless" : "by cable", null,
                wireless ? battery!.ApproxPercent : null, null, wireless ? "Windows reports four battery steps, so the percentage is approximate" : null));
        }
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        return new StatusReport(
            Application.ProductVersion, me.Id, Elevation.IsAdmin, me.StartTime, DateTime.Now, SettingsStore.FilePath, devices,
            Sampler.Latest?.Stats?.CpuTemp, CpuTemperature.Status, GameModeActive, CurrentGame, ActiveProfile?.Name, PenActive, HdrStatus());
    }

    private AppSettings? _importOnExit;

    /// <summary>
    /// Imported settings (General tab) take the place of the current ones by a restart, not in place: every part reads
    /// its settings as it starts. They're written as GearTray exits, after its own last saves (which would otherwise put
    /// the old ones back), and a new GearTray then starts once this one is gone.
    /// </summary>
    public void RestartWithSettings(AppSettings imported)
    {
        if (PreviewOnly) return;
        Log.Info("Settings imported: GearTray restarts to use them");
        // GearTray's own notes are about now, not about when the file was made.
        imported.Backup.LastCopied = DateTime.Now;
        imported.Backup.Warned = false;
        imported.HeadsetSound.WasOn = Settings.HeadsetSound.WasOn;
        (imported.Updates.LastChecked, imported.Updates.Told) = (null, Settings.Updates.Told);
        Settings.Firmware.Check = imported.Firmware.Check;
        imported.Firmware = Settings.Firmware;
        _importOnExit = imported;
        _ui.Post(_ => ExitThread(), null); // after the click that asked: exiting closes the window that button is on
    }

    /// <summary>
    /// Create or remove the logon task that starts GearTray with admin rights. Prompts for elevation if needed. Not on the
    /// UI thread: from a GearTray that isn't the installed one this installs it, and the installed one takes over.
    /// </summary>
    public bool SetStartup(bool enable)
    {
        try
        {
            if (Elevation.IsAdmin)
            {
                if (!enable) Elevation.UninstallStartupTask();
                else if (Elevation.InstallStartupTask()) _ui.Post(_ => RestartElevated(), null);
                return true;
            }
            return Elevation.RunElevated(enable ? "--install-startup" : "--uninstall-startup", wait: true);
        }
        catch (Exception ex)
        {
            Log.Error("Startup task", ex);
            return false;
        }
    }

    /// <summary>Hand over to an elevated instance (via the startup task if it exists, so there is no UAC prompt).</summary>
    public async void RestartElevated()
    {
        if (_handingOver) return;
        _handingOver = true;
        Program.ReleaseInstanceLock(); // on this thread, which took it
        // Off the UI thread: this GearTray only goes once the other one is there.
        bool declined = false;
        bool started = await Task.Run(() =>
        {
            if (Elevation.StartupTaskExists()) return Elevation.StartInstalled();
            declined = !Elevation.RunElevated("", wait: false);
            return !declined;
        });
        if (started) { ExitThread(); return; }
        _handingOver = false;
        Program.AcquireInstanceLock();
        if (!declined) ShowBalloon(15_000, "GearTray is still running without admin rights", Elevation.NotStartedNote, ToolTipIcon.Warning);
    }

    private bool _handingOver;

    /// <summary>
    /// At exit: a program profile's mouse profile and headset EQ put back as they were before it, the keyboard's game-mode
    /// light off (GearTray's game mode ends with it) and the base station's brightness back if the burn-in test was
    /// running. On the device thread, before that shuts down; waits at most 1.5 s.
    /// </summary>
    private void RestoreProfileDevices()
    {
        bool gameLight = _gameModeApplied == true;
        if (_mouseProfileBefore is null && _eqBefore is null && !gameLight && _brightnessBeforeTest is null) return;
        var keyboard = Devices.Get<RazerHuntsmanElite>();
        var mouse = Devices.Get<RogOmniMouse>();
        var headset = Devices.Get<ArctisNovaProWireless>();
        try
        {
            bool done = Devices.RunAsync(() =>
            {
                if (_mouseProfileBefore is int back && mouse is { Connected: true })
                {
                    try { mouse.SwitchProfile(back); _mouseProfileBefore = null; }
                    catch (Exception ex) { Log.Warn("Mouse profile at exit: " + ex.Message); }
                }
                if (_eqBefore is int eq && headset is { Connected: true })
                {
                    try
                    {
                        var have = headset.ReadState();
                        var want = have.Clone();
                        if (have.EqPreset == _eqSet) want.EqPreset = eq; // else one chosen by hand meanwhile: it stays
                        headset.ApplyState(want, have, save: headset.Saves != _savesBefore); // its memory holds this one unless something was saved since
                        _eqBefore = null;
                    }
                    catch (Exception ex) { Log.Warn("Headset EQ at exit: " + ex.Message); }
                }
                if (gameLight && keyboard is { Connected: true })
                {
                    try { keyboard.SetGameMode(false); _gameModeApplied = false; }
                    catch (Exception ex) { Log.Warn("Keyboard game-mode light at exit: " + ex.Message); }
                }
                if (_brightnessBeforeTest is int brightness && headset is { Connected: true })
                {
                    try { headset.SetScreenBrightness(brightness); _brightnessBeforeTest = null; }
                    catch (Exception ex) { Log.Warn("Base station brightness at exit: " + ex.Message); }
                }
            }).Wait(1500);
            if (!done) Log.Warn("The devices weren't put back before exit");
        }
        catch (Exception ex) { Log.Warn("Devices at exit: " + ex.Message); }
    }

    protected override void ExitThreadCore()
    {
        _exiting = true;
        // The window first: closing it can still use the effects engine and the keyboard hook (leaving the keyboard tab
        // puts the saved lighting back), so those must be alive. It also writes a settings change still waiting.
        _form?.Close();
        SaveSettingsIfPending();
        _saveTimer.Dispose();
        _screensTimer.Dispose();
        KeepHeldAlerts();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        Displays.Switched -= OnScreenSwitched;
        StopPc();
        _pen?.Dispose(); // lets go of anything the pen holds down, before the tablet closes
        _keepScreen?.Finish();
        _statusTimer.Dispose();
        _rescanTimer.Dispose();
        _idleTimer.Dispose();
        _lightTimer.Dispose();
        if (!PreviewOnly)
        {
            try { XInput.StopAll(); GamepadTriggers.Stop(); }   // never leave a controller rumbling
            catch (Exception ex) { Log.Warn($"Stopping controller vibration: {ex.Message}"); }
        }
        _effects.Dispose();
        if (!PreviewOnly) RestoreProfileDevices();
        _sound.Dispose();
        if (_screen.Running && !PreviewOnly)
        {
            _screen.Stop();                                   // hand the base station screen back…
            Devices.RunAsync(() => { }).Wait(1500);           // …before the device thread shuts down
            Settings.HeadsetScreen.WasShowing = false;
            SettingsStore.Save(Settings);
        }
        Sampler.Dispose();
        if (!PreviewOnly) History.Dispose();                  // the preview never started it: no "stopped" to write
        _hook.Dispose();
        _games.Dispose();
        _deviceWatcher?.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _currentIcon?.Dispose();
        Devices.Dispose();
        if (_importOnExit is { } imported)
        {
            SettingsStore.Save(imported); // last: nothing above may write the old settings over it …
            SettingsStore.Close();        // … nor anything still on its way back to this thread
            Program.StartAgainAfterExit();
        }
        Log.Info("GearTray exited");
        base.ExitThreadCore();
    }
}
