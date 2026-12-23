using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace GearTray.Util;

/// <summary>
/// One of Windows' own settings on the PC tab. Windows keeps it; GearTray reads it each time and writes it only when
/// asked. A value is a short text ("on", "144").
/// </summary>
/// <param name="id">Its name in pc-settings.json.</param>
/// <param name="name">What it's called on the tab, in the history and in the log.</param>
internal abstract class PcSetting(string id, string name)
{
    public string Id => id;
    public string Name => name;

    /// <summary>What it is now, or null when Windows doesn't say.</summary>
    public abstract string? Read();
    public abstract void Write(string value);

    /// <summary>Exactly how Windows has it now, to put it back later: more than the value where that isn't all (a registry value that isn't there).</summary>
    public virtual string Snapshot() => Read() ?? throw new InvalidOperationException("Windows doesn't say what it is now");
    public virtual void Restore(string snapshot) => Write(snapshot);
    /// <summary>The value a snapshot stands for.</summary>
    public virtual string ValueOf(string snapshot) => snapshot;

    /// <summary>Whether two values are the same to Windows.</summary>
    public virtual bool Same(string? a, string? b) => a == b;

    /// <summary>A value for people ("144 Hz").</summary>
    public virtual string Say(string value) => value;
}

/// <summary>
/// Changes Windows' settings for the PC tab, so that every change can be undone: what a setting was is written to
/// pc-settings.json, next to GearTray's settings, before it's changed the first time. That file isn't part of the settings
/// file or the backups: a file from somewhere else can't change the PC. Every change is read back, and noted in the
/// history. Also remembers the refresh rate chosen for each screen (see AfterSwitch).
/// </summary>
/// <param name="note">Writes a change into the history.</param>
/// <param name="screens">The screens in use; null for Windows' own.</param>
/// <param name="setRate">Sets a screen's refresh rate, for good or only until the next change; null for Windows' own.</param>
internal sealed class PcSettings(string file, Action<string> note, Func<IReadOnlyList<Displays.ScreenInfo>>? screens = null, Action<Displays.ScreenInfo, int, bool>? setRate = null)
{
    private sealed class Saved
    {
        public Dictionary<string, string>? Originals { get; set; } = [];
        public Dictionary<string, int>? Rates { get; set; } = [];
        /// <summary>The set of screens that was last seen with every screen on its chosen rate.</summary>
        public string? Settled { get; set; }
    }

    private readonly Lock _gate = new();

    /// <summary>What it was before GearTray changed it, as a value; null when it wasn't changed, or is that again.</summary>
    public string? Original(PcSetting s)
    {
        lock (_gate)
        {
            try { return Load().Originals!.TryGetValue(s.Id, out string? was) && s.ValueOf(was) is var value && !s.Same(value, s.Read()) ? value : null; }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return null; }
        }
    }

    /// <summary>
    /// Changes it. Throws, with a message for the user, when it can't be noted or Windows doesn't take it. Not on the UI
    /// thread: Windows tells every program about some of these, and one that hangs would hold the window up.
    /// </summary>
    /// <param name="was">What it was, when it's already on the new value to be tried out (a refresh rate).</param>
    public void Change(PcSetting s, string value, string? was = null)
    {
        lock (_gate)
        {
            var saved = Load();
            string before = was ?? s.Read() ?? throw new InvalidOperationException("Windows doesn't say what it is now");
            if (s.Same(before, value)) return;
            bool first = !saved.Originals!.TryGetValue(s.Id, out string? original);
            if (first)
            {
                saved.Originals[s.Id] = original = was ?? s.Snapshot();
                Save(saved); // before anything is changed
            }
            bool back = s.Same(s.ValueOf(original!), value);
            try
            {
                if (back) s.Restore(original!); else s.Write(value);
                string? now = s.Read();
                if (!s.Same(now, value)) throw new InvalidOperationException(now is null ? "Windows doesn't say what it is now" : $"Windows keeps it at {s.Say(now)}");
            }
            catch (Exception) when (first && s.Same(s.Read(), before))
            {
                saved.Originals.Remove(s.Id); // nothing was changed, so there's nothing to put back
                Save(saved);
                throw;
            }
            if (back) { saved.Originals.Remove(s.Id); Save(saved); }
            string text = $"{s.Name}: {s.Say(before)} → {s.Say(value)}";
            Log.Info($"PC setting: {text}{(back ? " (as it was)" : "")}");
            note(text);
        }
    }

    // ---------- a new refresh rate, tried first ----------

    private sealed record Trial(string Key, string Name, int Tried, int Old, long Since);
    private volatile Trial? _trial;

    /// <summary>A rate is on trial: neither kept nor gone back from yet.</summary>
    public bool Trying => _trial is not null;

    private IReadOnlyList<Displays.ScreenInfo> Screens() => (screens ?? Displays.Screens)();
    private void SetRate(Displays.ScreenInfo screen, int hz, bool save) => (setRate ?? ((s, rate, keep) => Displays.SetRate(s.Device, rate, keep)))(screen, hz, save);

    /// <summary>
    /// Puts the screen on a rate without saving it; KeepTrial or EndTrial must follow. The screen is looked up now: the
    /// name Windows has for it changes with the screens that are on.
    /// </summary>
    /// <returns>The rate it had.</returns>
    public int TryRate(string key, int hz)
    {
        lock (_gate)
        {
            EndTrial();
            var screen = Screens().FirstOrDefault(s => s.Key == key) ?? throw new InvalidOperationException("the screen isn't on now");
            _trial = new Trial(key, screen.Name, hz, screen.Hz, Environment.TickCount64); // first: whatever happens next, there's a way back
            try { SetRate(screen, hz, save: false); }
            catch (Exception) { EndTrial(); throw; }
            return screen.Hz;
        }
    }

    /// <summary>"Keep" was pressed: the rate is saved, noted, and kept over screen switches. If that fails, it goes back.</summary>
    public void KeepTrial()
    {
        lock (_gate)
        {
            if (_trial is not { } trial) throw new InvalidOperationException("the screens changed meanwhile, so it went back");
            try
            {
                var screen = Screens().FirstOrDefault(s => s.Key == trial.Key) ?? throw new InvalidOperationException("the screen isn't on any more");
                Change(new ScreenRate(screen, Screens, SetRate), Text(trial.Tried), was: Text(trial.Old));
                _trial = null;
                KeepRate(trial.Key, trial.Tried);
            }
            catch (Exception) when (_trial is not null) { EndTrial(); throw; }
        }
        static string Text(int hz) => hz.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Goes back to the rate from before the trial, if the screen is still on the tried one. Windows refuses to change
    /// screens for a moment while they change or the lock screen is up, so this tries for a while.
    /// </summary>
    /// <returns>False when it couldn't: the trial stays open, and EndStuckTrial goes on trying.</returns>
    public bool EndTrial(int attempts = 10)
    {
        lock (_gate)
        {
            if (_trial is not { } trial) return true;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    // A screen that's off comes up on its saved rate, the old one.
                    if (Screens().FirstOrDefault(s => s.Key == trial.Key) is { } screen && Near(screen.Hz, trial.Tried)) SetRate(screen, trial.Old, save: false);
                    _trial = null;
                    Log.Info($"{trial.Name}: back to {trial.Old} Hz, {trial.Tried} Hz wasn't kept");
                    return true;
                }
                catch (Exception ex)
                {
                    if (attempt >= attempts)
                    {
                        Log.Warn($"{trial.Name}: going back to {trial.Old} Hz doesn't work now ({ex.Message}); trying again every minute");
                        return false;
                    }
                    if (attempts > 1) Thread.Sleep(screens is null ? 300 : 0);
                }
            }
        }
    }

    /// <summary>Every minute: a trial that nobody ended (the window went away, or Windows refused).</summary>
    public void EndStuckTrial()
    {
        if (_trial is { } trial && Environment.TickCount64 - trial.Since > 30_000) EndTrial(attempts: 1);
    }

    // ---------- the refresh rate chosen for each screen ----------

    /// <summary>
    /// Windows remembers a rate for each combination of screens, so one set for two screens would be lost when a screen
    /// key shows another combination. The rate chosen on the tab is therefore kept here, per screen.
    /// </summary>
    public void KeepRate(string key, int hz)
    {
        lock (_gate)
        {
            var saved = Load();
            saved.Rates![key] = hz;
            Settle(saved);
            Save(saved);
        }
    }

    /// <summary>
    /// Before GearTray switches screens, and after any other change of the screens: a rate that was set in Windows since
    /// counts from then on. That's one that differs while the same screens are on as when all were on their chosen rates;
    /// with other screens on, Windows only brought up what it remembers for those.
    /// </summary>
    public void NoticeRates() => Rates(saved =>
    {
        var now = Screens();
        if (_trial is not null || saved.Settled != SetOf(now)) return false;
        bool changed = false;
        foreach (var screen in now)
            if (saved.Rates!.TryGetValue(screen.Key, out int wanted) && !Near(screen.Hz, wanted))
            {
                saved.Rates.Remove(screen.Key);
                changed = true;
                Log.Info($"{screen.Name}: its refresh rate was set to {screen.Hz} Hz elsewhere, so GearTray doesn't keep it at {wanted} Hz any more");
            }
        return changed;
    });

    /// <summary>Before GearTray switches screens. A rate still on trial goes back first, or Windows would remember it.</summary>
    public void BeforeSwitch()
    {
        EndTrial(attempts: 3);
        NoticeRates();
    }

    /// <summary>After it: each screen now on gets the rate chosen for it, if Windows brought it up on another.</summary>
    public void AfterSwitch() => Rates(saved =>
    {
        foreach (var screen in Screens())
        {
            if (!saved.Rates!.TryGetValue(screen.Key, out int wanted) || Near(screen.Hz, wanted) || !screen.Rates.Any(r => Near(r, wanted))) continue;
            try
            {
                SetRate(screen, wanted, save: true);
                Log.Info($"{screen.Name}: back to {wanted} Hz (Windows had {screen.Hz} Hz for these screens)");
            }
            catch (Exception ex) { Log.Warn($"{screen.Name}: {wanted} Hz couldn't be set after the switch: {ex.Message}"); } // the others still get theirs
        }
        string? before = saved.Settled;
        Settle(saved);
        return saved.Settled != before;
    });

    /// <summary>Notes the screens now on, if each is on its chosen rate.</summary>
    private void Settle(Saved saved)
    {
        var now = Screens();
        saved.Settled = now.All(s => !saved.Rates!.TryGetValue(s.Key, out int wanted) || Near(s.Hz, wanted)) ? SetOf(now) : null;
    }

    private static string SetOf(IEnumerable<Displays.ScreenInfo> now) => string.Join("|", now.Select(s => s.Key).Order(StringComparer.Ordinal));

    /// <summary>59.94 Hz is called 59 or 60 by turns.</summary>
    internal static bool Near(int a, int b) => Math.Abs(a - b) <= 1;

    /// <param name="work">Says whether what's saved has changed.</param>
    private void Rates(Func<Saved, bool> work)
    {
        lock (_gate)
            try
            {
                var saved = Load();
                if (saved.Rates!.Count > 0 && work(saved)) Save(saved);
            }
            catch (Exception ex) { Log.Warn("Keeping the refresh rates: " + ex.Message); } // the switch itself goes on
    }
    // ---------- the file ----------

    private Saved Load()
    {
        if (!File.Exists(file)) return new Saved();
        try
        {
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) ?? throw new JsonException("it's empty");
            saved.Originals ??= [];
            saved.Rates ??= [];
            return saved;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // It holds what the settings were: starting a new one would note the changed values as the originals.
            throw new InvalidOperationException($"{Path.GetFileName(file)}, which holds what your settings were, can't be read ({ex.Message})");
        }
    }

    private void Save(Saved saved)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            SafeFile.Write(file, JsonSerializer.Serialize(saved, new JsonSerializerOptions { WriteIndented = true }), durable: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"what it was can't be noted ({ex.Message})");
        }
    }
}

// ---------- the settings ----------

/// <summary>"Enhance pointer precision": the pointer goes further when the mouse moves faster.</summary>
internal sealed unsafe class MouseAcceleration() : PcSetting("mouse.acceleration", "Mouse acceleration")
{
    private const uint SPI_GETMOUSE = 3, SPI_SETMOUSE = 4;
    internal const uint UpdateAndTell = 1 | 2; // SPIF_UPDATEINIFILE, SPIF_SENDCHANGE
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool SystemParametersInfoW(uint action, uint param, void* data, uint winIni);

    /// <summary>Two thresholds and whether it's on, as Windows has them.</summary>
    public override string Snapshot()
    {
        int* v = stackalloc int[3];
        if (!SystemParametersInfoW(SPI_GETMOUSE, 0, v, 0)) throw new Win32Exception();
        return FormattableString.Invariant($"{v[0]},{v[1]},{v[2]}");
    }

    public override string? Read() => ValueOf(Snapshot());
    public override string ValueOf(string snapshot) => snapshot.EndsWith(",0", StringComparison.Ordinal) ? "off" : "on";
    public override void Write(string value) => Restore(value == "on" ? "6,10,1" : "0,0,0"); // what Windows' own box sets

    public override void Restore(string snapshot)
    {
        var parts = snapshot.Split(',').Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        if (parts.Length != 3) throw new FormatException("not a mouse setting");
        fixed (int* v = parts) if (!SystemParametersInfoW(SPI_SETMOUSE, 0, v, UpdateAndTell)) throw new Win32Exception();
    }
}

/// <summary>Windows' pointer speed, 1–20 (10 leaves the mouse's own movement as it is).</summary>
internal sealed unsafe class PointerSpeed() : PcSetting("mouse.speed", "Pointer speed")
{
    private const uint SPI_GETMOUSESPEED = 0x70, SPI_SETMOUSESPEED = 0x71;

    public override string? Read()
    {
        int v;
        return MouseAcceleration.SystemParametersInfoW(SPI_GETMOUSESPEED, 0, &v, 0) ? v.ToString(CultureInfo.InvariantCulture) : null;
    }

    public override void Write(string value)
    {
        int v = Math.Clamp(int.Parse(value, CultureInfo.InvariantCulture), 1, 20);
        if (!MouseAcceleration.SystemParametersInfoW(SPI_SETMOUSESPEED, 0, (void*)(nint)v, MouseAcceleration.UpdateAndTell)) throw new Win32Exception();
    }
}

/// <summary>An on/off value of the user's in the registry, as Windows' Settings app writes it.</summary>
/// <param name="absent">What it means when the value isn't there.</param>
internal sealed class RegistrySwitch(string id, string name, string key, string value, bool absent) : PcSetting(id, name)
{
    /// <summary>
    /// Settings > Gaming > Game Mode. Microsoft lists the value in its reference of Windows' settings; not there means on.
    /// </summary>
    public static RegistrySwitch GameMode => new("games.mode", "Windows' Game Mode", @"Software\Microsoft\GameBar", "AutoGameModeEnabled", absent: true);
    /// <summary>Settings > Gaming > Captures > Record what happened: Windows records all the time, to keep the last moments on a key press.</summary>
    public static RegistrySwitch BackgroundRecording => new("games.recording", "Background recording", @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled", absent: false);

    public override string Snapshot()
    {
        using var k = Registry.CurrentUser.OpenSubKey(key);
        return k?.GetValue(value) is int v ? FormattableString.Invariant($"dword {v}") : "not there";
    }

    public override string? Read() => ValueOf(Snapshot());
    public override string ValueOf(string snapshot) => (snapshot == "not there" ? absent : snapshot != "dword 0") ? "on" : "off";
    public override void Write(string on) => Restore(on == "on" ? "dword 1" : "dword 0");

    public override void Restore(string snapshot)
    {
        using var k = Registry.CurrentUser.CreateSubKey(key, writable: true);
        if (snapshot == "not there") k.DeleteValue(value, throwOnMissingValue: false);
        else k.SetValue(value, int.Parse(snapshot.AsSpan("dword ".Length), CultureInfo.InvariantCulture), RegistryValueKind.DWord);
    }
}

/// <summary>Windows' power plans, through its documented power functions.</summary>
internal static unsafe class Power
{
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out Guid* scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, in Guid scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr group, uint what, uint index, void* buffer, ref uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(IntPtr root, in Guid scheme, IntPtr group, IntPtr setting, void* buffer, ref uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, in Guid scheme, in Guid group, in Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, in Guid scheme, in Guid group, in Guid setting, uint value);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(void* memory);

    public static readonly Guid Video = new("7516b95f-f776-4464-8c53-06167f40cc99"), VideoIdle = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
    public static readonly Guid Sleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20"), SleepIdle = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");

    private static void Check(uint error) { if (error != 0) throw new Win32Exception((int)error); }

    public static Guid Active()
    {
        Check(PowerGetActiveScheme(IntPtr.Zero, out var scheme));
        try { return *scheme; }
        finally { LocalFree(scheme); }
    }

    public static void Activate(Guid plan) => Check(PowerSetActiveScheme(IntPtr.Zero, plan));

    /// <summary>The plans this PC has, by the names Windows shows.</summary>
    public static List<(Guid Id, string Name)> Plans()
    {
        var plans = new List<(Guid, string)>();
        for (uint i = 0; i < 64; i++)
        {
            Guid id;
            uint size = (uint)sizeof(Guid);
            if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16 /* ACCESS_SCHEME */, i, &id, ref size) != 0) break;
            plans.Add((id, NameOf(id)));
        }
        return plans;
    }

    public static string NameOf(Guid plan)
    {
        char* name = stackalloc char[256];
        uint size = 512;
        return PowerReadFriendlyName(IntPtr.Zero, plan, IntPtr.Zero, IntPtr.Zero, name, ref size) == 0 ? new string(name) : plan.ToString();
    }

    /// <summary>A plan's time in seconds while the PC is plugged in; 0 is never.</summary>
    public static uint Seconds(Guid plan, Guid group, Guid setting)
    {
        Check(PowerReadACValueIndex(IntPtr.Zero, plan, group, setting, out uint value));
        return value;
    }

    public static void SetSeconds(Guid plan, Guid group, Guid setting, uint value)
    {
        Check(PowerWriteACValueIndex(IntPtr.Zero, plan, group, setting, value));
        if (Active() == plan) Activate(plan); // Windows takes a plan's new values when it's made the active one
    }
}

internal sealed class PowerPlan() : PcSetting("power.plan", "Power plan")
{
    public override string? Read() => Power.Active().ToString();
    public override void Write(string value) => Power.Activate(new Guid(value));
    public override string Say(string value) => Power.NameOf(new Guid(value));
}

/// <summary>After how long without input something happens, in the power plan that was in use when this was made.</summary>
internal sealed class PowerTime(string id, string name, Guid group, Guid setting) : PcSetting($"{id}:{Power.Active()}", name)
{
    private readonly Guid _plan = Power.Active();
    public static PowerTime ScreenOff() => new("power.screen", "Screens turn off", Power.Video, Power.VideoIdle);
    public static PowerTime Sleep() => new("power.sleep", "The PC sleeps", Power.Sleep, Power.SleepIdle);

    public override string? Read() => Power.Seconds(_plan, group, setting).ToString(CultureInfo.InvariantCulture);
    public override void Write(string value) => Power.SetSeconds(_plan, group, setting, uint.Parse(value, CultureInfo.InvariantCulture));
    public override string Say(string value) => Time(int.Parse(value, CultureInfo.InvariantCulture));

    public static string Time(int seconds) => seconds == 0 ? "never"
        : seconds % 3600 == 0 ? (seconds == 3600 ? "after 1 hour" : $"after {seconds / 3600} hours")
        : seconds % 60 == 0 ? (seconds == 60 ? "after 1 minute" : $"after {seconds / 60} minutes") : $"after {seconds} seconds";
}

/// <summary>A screen's refresh rate. The screen is found again by its key, since its name in Windows (DISPLAY2) can change.</summary>
/// <param name="screens">For the checks; else Windows'.</param>
internal sealed class ScreenRate(Displays.ScreenInfo screen, Func<IReadOnlyList<Displays.ScreenInfo>>? screens = null, Action<Displays.ScreenInfo, int, bool>? set = null)
    : PcSetting($"screen.rate:{screen.Key}", $"{screen.Name} refresh rate")
{
    private Displays.ScreenInfo? Now() => (screens ?? Displays.Screens)().FirstOrDefault(s => s.Key == screen.Key);
    public override string? Read() => Now()?.Hz.ToString(CultureInfo.InvariantCulture);
    public override bool Same(string? a, string? b) => a == b || (int.TryParse(a, out int x) && int.TryParse(b, out int y) && PcSettings.Near(x, y));

    public override void Write(string value)
    {
        var now = Now() ?? throw new InvalidOperationException("the screen isn't on now");
        int hz = int.Parse(value, CultureInfo.InvariantCulture);
        if (set is not null) set(now, hz, true); else Displays.SetRate(now.Device, hz, save: true);
    }

    public override string Say(string value) => value + " Hz";
}
internal sealed class ScreenHdr(Displays.ScreenInfo screen) : PcSetting($"screen.hdr:{screen.Key}", $"{screen.Name} HDR")
{
    public override string? Read() => Displays.Find(screen.Key)?.Hdr switch { true => "on", false => "off", _ => null };
    public override void Write(string value) => Displays.SetHdr(Displays.Find(screen.Key) ?? throw new InvalidOperationException("the screen isn't on now"), value == "on");
}
