using GearTray.Devices;
using GearTray.Effects;
using GearTray.Input;

namespace GearTray.Util;

public enum TrayBatterySource { Lowest, Mouse, Headset, Controller }

/// <summary>
/// App preferences (settings.json; see Log.Directory for where). Mouse and headset settings live in the devices
/// themselves; keyboard lighting is kept here because the keyboard can't report its current effect.
/// </summary>
public sealed class AppSettings
{
    /// <summary>The settings window's look: dark, light, or (null, until the switch is used) Windows' app mode.</summary>
    public bool? DarkMode { get; set; }
    public KeyboardLightingSettings Keyboard { get; set; } = new();
    public KeyboardFeatureSettings KeyboardFeatures { get; set; } = new();
    public MouseBatteryLightSettings MouseBatteryLight { get; set; } = new();
    public ControllerSettings Controller { get; set; } = new();
    public TabletSettings Tablet { get; set; } = new();
    public HeadsetScreenSettings HeadsetScreen { get; set; } = new();
    public HeadsetSoundSettings HeadsetSound { get; set; } = new();
    public HistorySettings History { get; set; } = new();
    public BackupSettings Backup { get; set; } = new();
    public UpdateSettings Updates { get; set; } = new();
    public FirmwareSettings Firmware { get; set; } = new();
    public List<ProgramProfile> ProgramProfiles { get; set; } = [];
    public bool LightsOff { get; set; }
    public MouseLightingSettings? MouseLightingBeforeOff { get; set; }
    /// <summary>GearTray has turned down the light of a keyboard that was never set up in it (so a restart can turn it up again).</summary>
    public bool KeyboardTurnedDown { get; set; }
    public TrayBatterySource TrayBattery { get; set; } = TrayBatterySource.Lowest;
    [Between(5, 50)] public int LowBatteryPercent { get; set; } = 15;
    public bool LowBatteryNotifications { get; set; } = true;
    /// <summary>Settings blocks (e.g. "keyboard.macros") and whole tabs ("tab.controller") hidden by the user.</summary>
    public List<string> HiddenSections { get; set; } = [];

    public bool IsHidden(string id) => HiddenSections.Contains(id, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Arctis base station screen.</summary>
public sealed class HeadsetScreenSettings
{
    /// <summary>Show GearTray's screen (home page, now playing, PC stats) instead of the base station's own.</summary>
    public bool Dashboard { get; set; }
    /// <summary>Add a "now playing" page while music or video plays.</summary>
    public bool ShowNowPlaying { get; set; } = true;
    /// <summary>Add a PC stats page while a game runs.</summary>
    public bool ShowPcStats { get; set; } = true;
    /// <summary>Short pop-ups for game mode, program profiles and the controller connecting.</summary>
    public bool ShowPopups { get; set; } = true;
    /// <summary>A server (IP address or name) pinged every second; the home page shows "Server: On" or "Off". Empty = none.</summary>
    public string PingHost { get; set; } = "";
    /// <summary>
    /// The place for the home page's weather (at the end of the bottom row): as typed, as found by Open-Meteo's place
    /// search ("Copenhagen, Capital Region, Denmark"), and its coordinates. No coordinates = no weather.
    /// </summary>
    public string WeatherPlace { get; set; } = "";
    public string WeatherFound { get; set; } = "";
    [Between(-90, 90)] public double? WeatherLatitude { get; set; }
    [Between(-180, 180)] public double? WeatherLongitude { get; set; }
    /// <summary>
    /// How long each page stays up before the next one, in seconds (when more than one page applies). ClockSeconds is the
    /// home page's, named from when that page was just a clock (kept so saved settings carry over).
    /// </summary>
    [Between(2, 300)] public int ClockSeconds { get; set; } = 8;
    [Between(2, 300)] public int NowPlayingSeconds { get; set; } = 6;
    [Between(2, 300)] public int PcStatsSeconds { get; set; } = 8;
    /// <summary>When the PC goes to sleep, leave the screen black instead of handing it back to the base station.</summary>
    public bool DarkWhileAsleep { get; set; } = true;
    /// <summary>Move the picture by a pixel every minute (against burn-in).</summary>
    public bool ShiftPicture { get; set; } = true;
    /// <summary>Black screen after OffWhenIdleMinutes without mouse or keyboard input (not while a game runs).</summary>
    public bool OffWhenIdle { get; set; } = true;
    [Between(1, 240)] public int OffWhenIdleMinutes { get; set; } = 10;
    /// <summary>The dashboard was showing when GearTray last ran (so the screen gets handed back at startup if needed).</summary>
    public bool WasShowing { get; set; }
}

/// <summary>
/// Sound follows the headset (see HeadsetSound): Windows' default output while the headset is on, and while it's off. An
/// output is kept by Windows' id for it and by its name, since the id changes with the USB port.
/// </summary>
public sealed class HeadsetSoundSettings
{
    public bool Follow { get; set; }
    public string OnId { get; set; } = "";
    public string OnName { get; set; } = "";
    public string OffId { get; set; } = "";
    public string OffName { get; set; } = "";
    /// <summary>Whether the headset was on when last seen, so turning it on or off while GearTray wasn't running counts too.</summary>
    public bool? WasOn { get; set; }
}

/// <summary>
/// The PC's history (Insights tab): what is recorded and how long it's kept. Never recorded, whatever is ticked: key
/// presses, mouse or controller input, window titles, which (non-game) programs are used, music, the screen, sound,
/// serial numbers, network addresses or the weather place.
/// </summary>
public sealed class HistorySettings
{
    /// <summary>Master switch; off records nothing at all.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>CPU, GPU, temperatures, memory, frame rate: every second in games, min/avg/max per minute otherwise.</summary>
    public bool Performance { get; set; } = true;
    /// <summary>Download and upload speed in the performance rows.</summary>
    public bool Network { get; set; } = true;
    /// <summary>One row per game session.</summary>
    public bool Sessions { get; set; } = true;
    public bool Batteries { get; set; } = true;
    /// <summary>Devices connecting, sleep and wake, displays on and off, GearTray starting and stopping.</summary>
    public bool Events { get; set; } = true;
    /// <summary>The hardware list (and its changes, like a new GPU driver) and disk health, once a day.</summary>
    public bool Hardware { get; set; } = true;
    /// <summary>Crashes, unexpected shutdowns, hardware errors and driver resets from Windows' event log, hourly.</summary>
    public bool WindowsProblems { get; set; } = true;
    /// <summary>Every frame's time in games, one file per session (about 3 MB an hour at 240 fps).</summary>
    public bool FrameTimes { get; set; }
    /// <summary>
    /// "What was busy": only while the PC is busy without a game, or a game stutters, the three busiest programs by name
    /// (never paths, command lines or window titles), as "busy" events. Nothing while the PC is quiet.
    /// </summary>
    public bool BusyPrograms { get; set; } = true;
    /// <summary>New and removed programs that start by themselves (Run keys, startup folders, tasks, services, drivers), hourly.</summary>
    public bool Startup { get; set; } = true;

    /// <summary>Windows notifications when the history notices something wrong (each kind needs its part recorded).</summary>
    public bool Notify { get; set; } = true;
    /// <summary>Defender: a threat it didn't deal with, protection off, tamper protection, a new exclusion.</summary>
    public bool NotifySecurity { get; set; } = true;
    /// <summary>A new program that starts by itself, Windows' own left out.</summary>
    public bool NotifyStartup { get; set; } = true;
    /// <summary>Game crashes, unexpected shutdowns, hardware, driver and disk errors, a disk nearly full or worn out.</summary>
    public bool NotifyProblems { get; set; } = true;
    /// <summary>Busy without a game for long (GPU 10 min, CPU 30 min), uploading for 10 min, memory nearly full.</summary>
    public bool NotifyBusy { get; set; } = true;
    /// <summary>CPU at 95 °C or GPU at 85 °C for 2 minutes.</summary>
    public bool NotifyHot { get; set; } = true;

    /// <summary>Compress finished files older than this many days; 0 = never.</summary>
    [Between(0, 365)] public int CompressAfterDays { get; set; } = 7;
    /// <summary>Delete the per-second and per-minute rows after this many days; 0 = keep them. Summaries stay.</summary>
    [Between(0, 3650)] public int KeepDetailDays { get; set; } = 90;
    /// <summary>Delete frame-time files after this many days; 0 = keep them.</summary>
    [Between(0, 365)] public int KeepFrameTimesDays { get; set; } = 14;
}

/// <summary>The dated copies of all settings (see Backups).</summary>
public sealed class BackupSettings
{
    /// <summary>Make copies by itself.</summary>
    public bool Automatic { get; set; } = true;
    /// <summary>A second folder for the copies, or empty.</summary>
    public string Folder { get; set; } = "";
    /// <summary>When the second folder last had the newest copy (at first: when it was picked), and whether the user was told that it has been long.</summary>
    public DateTime? LastCopied { get; set; }
    public bool Warned { get; set; }
}

/// <summary>Looking for a newer .NET, which is built into GearTray.exe (see DotnetUpdate).</summary>
public sealed class UpdateSettings
{
    /// <summary>Once a day, read Microsoft's public list of .NET releases.</summary>
    public bool Check { get; set; } = true;
    public DateTime? LastChecked { get; set; }
    /// <summary>The answer: the newest version (empty: never asked), whether it fixes security holes, and when Microsoft's support for this line ends.</summary>
    public string Newest { get; set; } = "";
    public bool Security { get; set; }
    public DateTime? SupportEnds { get; set; }
    /// <summary>The version the user was last told about, so each is told once.</summary>
    public string Told { get; set; } = "";
}

/// <summary>Looking for newer firmware (see FirmwareCheck), and what was found.</summary>
public sealed class FirmwareSettings
{
    /// <summary>Once a week, ask ASUS about the motherboard and mouse, and look at the controller's version.</summary>
    public bool Check { get; set; } = true;
    public DateTime? LastChecked { get; set; }
    public FirmwareNote Motherboard { get; set; } = new();
    public FirmwareNote Mouse { get; set; } = new();
    /// <summary>Newest is the controller's own version here, while it's one that's known to be old.</summary>
    public FirmwareNote Controller { get; set; } = new();
    /// <summary>When the user was last reminded to look for the devices GearTray can't check (at first: when it began to count).</summary>
    public DateTime? Reminded { get; set; }
}

public sealed class FirmwareNote
{
    /// <summary>The product this is about.</summary>
    public string Of { get; set; } = "";
    public string Newest { get; set; } = "";
    public DateTime? Released { get; set; }
    /// <summary>When the user was told, or null when there's nothing to tell.</summary>
    public DateTime? Noticed { get; set; }
}

/// <summary>Xbox controller preferences.</summary>
public sealed class ControllerSettings
{
    public bool LowBatteryNotification { get; set; } = true;
    /// <summary>Rumble strength for the test buttons, 0–100.</summary>
    [Between(10, 100)] public int TestStrength { get; set; } = 60;
    /// <summary>Set the Xbox button light whenever a controller connects. Off: Windows' own light is left alone.</summary>
    public bool LightCustom { get; set; }
    public XboxLedMode LightMode { get; set; } = XboxLedMode.On;
    /// <summary>0–47 (XboxGip.MaxBrightness); Windows uses 20.</summary>
    [Between(0, XboxGip.MaxBrightness)] public int LightBrightness { get; set; } = XboxGip.DefaultBrightness;
}

/// <summary>Wacom tablet: GearTray as its basic driver (see Input.PenDriver).</summary>
public sealed class TabletSettings
{
    /// <summary>The Screen value for all screens together.</summary>
    public const string AllScreens = "*";
    /// <summary>The pen moves the cursor. Off: GearTray only reads the tablet's battery.</summary>
    public bool DrivePen { get; set; } = true;
    /// <summary>The screen the tablet stands for: a monitor device name (\\.\DISPLAY1), null for the main screen, "*" for all.</summary>
    public string? Screen { get; set; }
    /// <summary>Use only the part of the tablet with the screen's shape, so what's drawn isn't stretched.</summary>
    public bool KeepProportions { get; set; } = true;
    /// <summary>The tablet turned around (ExpressKeys on the right), for the left hand.</summary>
    public bool LeftHanded { get; set; }
    /// <summary>The side button nearer the tip.</summary>
    public PenButtonAction LowerButton { get; set; } = PenButtonAction.RightClick;
    public PenButtonAction UpperButton { get; set; } = PenButtonAction.MiddleClick;

    /// <summary>
    /// These settings as the pen's mapping, with the screens as they are now (call again after a display change). A
    /// screen that isn't connected falls back to the main one.
    /// </summary>
    public PenMapping ToMapping()
    {
        var desktop = SystemInformation.VirtualScreen;
        var target = Screen == AllScreens ? desktop
            : (System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == Screen) ?? System.Windows.Forms.Screen.PrimaryScreen)?.Bounds ?? desktop;
        return new PenMapping(target, desktop, KeepProportions, LeftHanded, LowerButton, UpperButton);
    }
}

/// <summary>
/// While one of Programs is the program in front, these settings apply; when it leaves, the normal ones come back.
/// Any part left null is not changed.
/// </summary>
public sealed class ProgramProfile
{
    public string Name { get; set; } = "Profile";
    public bool Enabled { get; set; } = true;
    public List<string> Programs { get; set; } = [];
    public KeyboardLightingSettings? KeyboardLighting { get; set; }
    public bool? GameMode { get; set; }
    /// <summary>Mouse onboard profile (1-based) to switch to.</summary>
    [Between(1, 5)] public int? MouseProfile { get; set; }
    /// <summary>Headset EQ preset id to switch to.</summary>
    [Between(0, 18)] public int? HeadsetEqPreset { get; set; }

    public override string ToString()
    {
        var parts = new List<string>();
        if (KeyboardLighting is not null) parts.Add($"keyboard {KeyboardLighting.Effect}");
        if (GameMode is bool g) parts.Add(g ? "game mode on" : "game mode off");
        if (MouseProfile is int p) parts.Add($"mouse profile {p}");
        if (HeadsetEqPreset is int e) parts.Add($"EQ {e}");
        return $"{(Enabled ? "" : "(off) ")}{Name}: {string.Join(", ", Programs)} → {(parts.Count == 0 ? "nothing" : string.Join(", ", parts))}";
    }
}

public sealed class KeyboardLightingSettings
{
    /// <summary>False until the user picks lighting in GearTray; until then the keyboard is left alone at startup.</summary>
    public bool Configured { get; set; }
    public KeyboardEffect Effect { get; set; } = KeyboardEffect.Spectrum;
    [HexColor] public string Color { get; set; } = "#FF0000";
    [Between(0, 100)] public int Brightness { get; set; } = 100;
    public bool WaveRightToLeft { get; set; }
    [Between(1, 3)] public int Speed { get; set; } = 2;
    /// <summary>Ambient: monitor device name (\\.\DISPLAY1); null = primary.</summary>
    public string? AmbientMonitor { get; set; }
    /// <summary>Ambient: true = keys show the picture's layout, false = whole keyboard in the average color.</summary>
    public bool AmbientFollowPicture { get; set; } = true;
    /// <summary>Ambient: extra color saturation in percent.</summary>
    [Between(0, 150)] public int AmbientSaturation { get; set; } = 40;
    /// <summary>Per-key colors for the Custom effect: 9 rows × 22 columns as "RRGGBB" strings (row-major); empty = all off.</summary>
    [HexColor] public List<string> CustomColors { get; set; } = [];
    /// <summary>Ripple: the background color the waves travel over.</summary>
    [HexColor] public string Color2 { get; set; } = "#000000";

    public KeyboardLighting ToLighting() => new(Effect, ColorUtil.Parse(Color), Brightness, WaveRightToLeft, Speed);
    public AmbientOptions ToAmbient() => new(AmbientMonitor, AmbientFollowPicture, AmbientSaturation);

    /// <summary>The Custom layout as frame bytes (rows × cols × RGB).</summary>
    public byte[] CustomFrame()
    {
        var frame = new byte[RazerHuntsmanElite.MatrixRows * RazerHuntsmanElite.MatrixCols * 3];
        for (int i = 0; i < CustomColors.Count && i * 3 + 2 < frame.Length; i++)
        {
            var c = ColorUtil.Parse("#" + CustomColors[i].TrimStart('#'));
            frame[i * 3] = c.R; frame[i * 3 + 1] = c.G; frame[i * 3 + 2] = c.B;
        }
        return frame;
    }

    public KeyboardLightingSettings With(KeyboardLighting l) => new()
    {
        Configured = true, Effect = l.Effect, Color = ColorUtil.ToHex(l.Color), Brightness = l.Brightness,
        WaveRightToLeft = l.WaveRightToLeft, Speed = l.Speed,
        AmbientMonitor = AmbientMonitor, AmbientFollowPicture = AmbientFollowPicture, AmbientSaturation = AmbientSaturation,
        CustomColors = [.. CustomColors], Color2 = Color2,
    };

    public KeyboardLightingSettings Clone()
    {
        var c = With(ToLighting());
        c.Configured = Configured;
        return c;
    }
}

/// <summary>One row of the Shortcuts list: blocked normally, and blocked while a game is in front or game mode is on.</summary>
public sealed class ShortcutChoice
{
    public bool Off { get; set; }
    public bool OffInGames { get; set; }
}

/// <summary>Keyboard features that GearTray provides in software (they work with any keyboard).</summary>
public sealed class KeyboardFeatureSettings
{
    /// <summary>The choice for a row, or its default when the user hasn't changed it.</summary>
    internal ShortcutChoice Choice(Input.ShortcutEntry e) =>
        Shortcuts.TryGetValue(e.Id, out var c) ? c : new ShortcutChoice { Off = e.DefaultOff, OffInGames = e.DefaultOff };

    /// <summary>Game mode switched on by hand (tray menu or settings).</summary>
    public bool GameModeManual { get; set; }
    /// <summary>Game mode switches on by itself while a game is the program in front.</summary>
    public bool GameModeAuto { get; set; }
    /// <summary>Block the shortcuts as the Shortcuts list says (off: nothing blocked, Windows' settings as they were).</summary>
    public bool BlockShortcuts { get; set; }
    /// <summary>
    /// The user's choice per row of the Shortcuts list (ShortcutEntry.Id). Rows not in here use their default:
    /// blocked both times, except Alt+Tab.
    /// </summary>
    public Dictionary<string, ShortcutChoice> Shortcuts { get; set; } = [];
    /// <summary>Program names counted as games besides the Steam/Epic/Xbox/GOG library folders.</summary>
    public List<string> ExtraGames { get; set; } = [];
    /// <summary>Program names never counted as games.</summary>
    public List<string> IgnoredApps { get; set; } = [];
    public List<KeyRemap> Remaps { get; set; } = [];
    public List<Macro> Macros { get; set; } = [];
    public bool LightsOffWhenDisplayOff { get; set; } = true;
    /// <summary>Turn keyboard lights off after this many idle minutes; 0 = never.</summary>
    [Between(0, 1440)] public int LightsOffIdleMinutes { get; set; }
}

/// <summary>Mouse wheel dark normally, lit only when the battery runs low (and, optionally, once it has charged).</summary>
public sealed class MouseBatteryLightSettings
{
    public bool Enabled { get; set; }
    [Between(5, 50)] public int Threshold { get; set; } = 20;
    [HexColor] public string Color { get; set; } = "#FF0000";
    /// <summary>Steady color while on the cable once the battery reaches ChargedThreshold.</summary>
    public bool ChargedEnabled { get; set; }
    [Between(50, 100)] public int ChargedThreshold { get; set; } = 100;
    [HexColor] public string ChargedColor { get; set; } = "#00FF00";
}

public sealed class MouseLightingSettings
{
    public MouseLightMode Mode { get; set; }
    [HexColor] public string Color { get; set; } = "#000000";
    [Between(0, 100)] public int Brightness { get; set; }

    public MouseLighting ToLighting() => new(Mode, ColorUtil.Parse(Color), Brightness);
    public static MouseLightingSettings From(MouseLighting l) => new() { Mode = l.Mode, Color = ColorUtil.ToHex(l.Color), Brightness = l.Brightness };
}

public static class ColorUtil
{
    /// <summary>Plain ARGB color (never a "known" named color), so equality checks are reliable.</summary>
    public static Color Plain(Color c) => System.Drawing.Color.FromArgb(255, c.R, c.G, c.B);
    public static Color Parse(string hex) => Plain(ColorTranslator.FromHtml(hex));
    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
