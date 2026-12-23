using GearTray.Util;

namespace GearTray.Devices;

/// <summary>What a backup needs of a mouse that keeps its settings itself.</summary>
public interface IMouseStore
{
    string Name { get; }
    (int Min, int Max) DpiRange { get; }
    bool HasLighting { get; }
    /// <summary>Its polling rate can only be read (Polling Rate Booster).</summary>
    bool Booster { get; }
    int GetProfile();
    void SwitchProfile(int oneBased);
    void SwitchProfileAndSave(int oneBased);
    MouseSettings ReadSettings();
    void ApplySettings(MouseSettings want, MouseSettings have);
    MouseAction[] ReadButtons();
    void WriteButtons(IReadOnlyDictionary<int, MouseAction> changes);
    MouseLighting ReadCurrentLighting();
    void ApplyLighting(MouseLighting l, bool persist);
}

/// <summary>What a backup needs of the headset's base station.</summary>
public interface IHeadsetStore
{
    HeadsetState ReadState();
    void ApplyState(HeadsetState want, HeadsetState have, bool save = true);
}

/// <summary>What the devices keep themselves, as last read: the part of a backup that isn't GearTray's own settings.</summary>
public sealed class DeviceBackup
{
    public MouseBackup? Mouse { get; set; }
    public HeadsetBackup? Headset { get; set; }
}

public sealed class MouseBackup
{
    public string Model { get; set; } = "";
    /// <summary>By onboard profile, 1–5.</summary>
    public SortedDictionary<int, MouseProfileBackup> Profiles { get; set; } = [];

    /// <summary>
    /// The profile in use, or all five: then the mouse is switched to each for a moment and back (never saved, so a power
    /// cycle can't leave it on another).
    /// </summary>
    /// <param name="home">The profile to call the one in use, when an earlier reading or restore couldn't go back to it.</param>
    /// <param name="ownLight">The light to note for the profile in use, whose real one GearTray has replaced; see MouseLight.</param>
    public static MouseBackup Read(IMouseStore mouse, bool all, MouseLight ownLight, int? home = null)
    {
        var backup = new MouseBackup { Model = mouse.Name };
        int inUse = home ?? mouse.GetProfile();
        if (home is not null) Switch(mouse, inUse);
        backup.Profiles[inUse] = MouseProfileBackup.Read(mouse, ownLight);
        if (!all) return backup;
        try
        {
            foreach (int n in Enumerable.Range(1, 5).Where(n => n != inUse))
            {
                Switch(mouse, n);
                backup.Profiles[n] = MouseProfileBackup.Read(mouse, new(false, null));
            }
        }
        finally { Switch(mouse, inUse); }
        return backup;
    }

    /// <summary>
    /// Switches and looks whether it did: a switch that got lost on the way would put one profile's settings into another.
    /// </summary>
    private static void Switch(IMouseStore mouse, int profile)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            mouse.SwitchProfile(profile);
            for (int look = 0; look < 4; look++)
            {
                if (mouse.GetProfile() == profile) return;
                Thread.Sleep(25);
            }
        }
        throw new InvalidOperationException($"the mouse didn't switch to profile {profile}");
    }

    /// <summary>These profiles over the ones known before (a reading of only the profile in use keeps the others).</summary>
    public MouseBackup Over(MouseBackup? before)
    {
        if (before is null || before.Model != Model) return this;
        var both = new MouseBackup { Model = Model };
        foreach (var (n, p) in before.Profiles) both.Profiles[n] = p;
        foreach (var (n, p) in Profiles) both.Profiles[n] = p;
        return both;
    }

    /// <summary>What is different, a line each ("Profile 1: DPI: 800, 1600 → 400, 800"). Only profiles both have.</summary>
    public static List<string> Changes(MouseBackup now, MouseBackup then) =>
        [.. then.Profiles.Where(p => now.Profiles.ContainsKey(p.Key))
            .SelectMany(p => MouseProfileBackup.Changes(now.Profiles[p.Key], p.Value).Select(c => $"Profile {p.Key}: {c}"))];

    /// <summary>
    /// Puts the profiles back, writing only what differs, and ends on the profile in use before (the mouse's save command
    /// also saves which profile it's on). A value that can't be used is left as the mouse has it, and named in skipped.
    /// </summary>
    /// <param name="home">The profile to end on, when it isn't sure that the mouse is on it.</param>
    /// <param name="keepLight">GearTray shows its own light on the profile in use (battery light, lights off): that one is left alone.</param>
    public void Restore(IMouseStore mouse, bool keepLight, List<string> skipped, int? home = null)
    {
        if (mouse.Name != Model) throw new InvalidOperationException($"the backup is from another mouse ({Model})");
        int inUse = home ?? mouse.GetProfile();
        bool wrote = home is not null; // an earlier try may have saved another profile as the one in use
        try
        {
            foreach (var (n, p) in Profiles)
            {
                if (n is < 1 or > 5) { skipped.Add($"Profile {n}: the mouse has five"); continue; }
                Switch(mouse, n);
                try { wrote |= p.Restore(mouse, keepLight && n == inUse, what => skipped.Add($"Profile {n}: {what}")); }
                catch { wrote = true; throw; } // it may have saved some of it already, and with it this profile as the one in use
            }
        }
        finally
        {
            Switch(mouse, inUse);
            if (wrote) mouse.SwitchProfileAndSave(inUse);
        }
    }
}

/// <summary>
/// The light of the mouse's profile in use, when what the mouse shows isn't the user's choice. Replaced: GearTray put
/// something else there, and User is what it replaced (null: not known, as with the battery light).
/// </summary>
public readonly record struct MouseLight(bool Replaced, MouseLightingSettings? User);

public sealed class MouseButtonBackup
{
    public string Button { get; set; } = "";
    public string Does { get; set; } = "";
    [Between(0, 255)] public int Code { get; set; }
    [Between(0, 255)] public int Type { get; set; }
}

public sealed class MouseProfileBackup
{
    public DateTime ReadAt { get; set; }
    public List<int> Dpi { get; set; } = [];
    [HexColor] public List<string> DpiColors { get; set; } = [];
    public int Stage { get; set; }
    public int PollingHz { get; set; }
    public int DebounceMs { get; set; }
    public bool AngleSnapping { get; set; }
    public int AngleTuning { get; set; }
    public int Acceleration { get; set; }
    public int Deceleration { get; set; }
    public bool LiftOffHigh { get; set; }
    /// <summary>0 = never.</summary>
    public int SleepMinutes { get; set; }
    public int LowBatteryWarning { get; set; }
    public List<MouseButtonBackup> Buttons { get; set; } = [];
    /// <summary>Null: not known, or none of the mouse's own.</summary>
    public MouseLightingSettings? Light { get; set; }

    internal static MouseProfileBackup Read(IMouseStore mouse, MouseLight light)
    {
        var s = Whole(mouse.ReadSettings());
        var buttons = mouse.ReadButtons();
        return new MouseProfileBackup
        {
            ReadAt = DateTime.Now,
            Dpi = [.. s.Dpi], DpiColors = [.. s.DpiColors.Select(c => ColorUtil.ToHex(c).TrimStart('#'))], Stage = s.ActiveStage,
            PollingHz = s.PollingHz, DebounceMs = s.DebounceMs, AngleSnapping = s.AngleSnapping, AngleTuning = s.AngleTuning,
            Acceleration = s.Acceleration, Deceleration = s.Deceleration, LiftOffHigh = s.LiftOffHigh,
            SleepMinutes = s.SleepMinutes, LowBatteryWarning = s.LowBatteryWarning,
            Buttons = [.. buttons.Select((a, i) => new MouseButtonBackup { Button = RogOmniMouse.ButtonSlots[i].Name, Does = a.Name, Code = a.Code, Type = a.Type })],
            Light = light.Replaced ? light.User : mouse.HasLighting ? MouseLightingSettings.From(mouse.ReadCurrentLighting()) : null,
        };
    }

    private static MouseSettings Whole(MouseSettings s) => s.Complete ? s : throw new TimeoutException("the mouse didn't tell all of its settings");

    internal static IEnumerable<string> Changes(MouseProfileBackup now, MouseProfileBackup then)
    {
        string? Change<T>(string what, T a, T b) => EqualityComparer<T>.Default.Equals(a, b) ? null : $"{what}: {a} → {b}";
        string List<T>(IEnumerable<T> values) => string.Join(", ", values);
        string OnOff(bool on) => on ? "on" : "off";
        var changes = new List<string?>
        {
            Change("DPI", List(now.Dpi), List(then.Dpi)), Change("DPI colors", List(now.DpiColors), List(then.DpiColors)), Change("DPI stage in use", now.Stage, then.Stage),
            Change("polling rate", $"{now.PollingHz} Hz", $"{then.PollingHz} Hz"), Change("button response", $"{now.DebounceMs} ms", $"{then.DebounceMs} ms"),
            Change("angle snapping", OnOff(now.AngleSnapping), OnOff(then.AngleSnapping)), Change("angle tuning", $"{now.AngleTuning}°", $"{then.AngleTuning}°"),
            Change("acceleration", now.Acceleration, then.Acceleration), Change("deceleration", now.Deceleration, then.Deceleration),
            Change("lift-off distance", now.LiftOffHigh ? "high" : "low", then.LiftOffHigh ? "high" : "low"),
            Change("sleeps after", Minutes(now.SleepMinutes), Minutes(then.SleepMinutes)), Change("low-battery warning", $"{now.LowBatteryWarning}%", $"{then.LowBatteryWarning}%"),
        };
        foreach (var b in then.Buttons)
            if (now.Buttons.FirstOrDefault(x => x.Button == b.Button) is { } has && (has.Code != b.Code || has.Type != b.Type))
                changes.Add($"{b.Button}: {MouseAction.Find((byte)has.Code, (byte)has.Type)} → {MouseAction.Find((byte)b.Code, (byte)b.Type)}");
        if (now.Light is { } n && then.Light is { } t) changes.Add(Change("lighting", Describe(n), Describe(t)));
        return changes.OfType<string>();

        static string Minutes(int m) => m == 0 ? "never" : $"{m} min";
        static string Describe(MouseLightingSettings l) => l.Mode == MouseLightMode.Off ? "off"
            : $"{l.Mode}{(MouseLighting.UsesColor.Contains(l.Mode) ? " " + l.Color : "")} {l.Brightness}%";
    }

    /// <returns>Whether anything was written.</returns>
    internal bool Restore(IMouseStore mouse, bool keepLight, Action<string> skip)
    {
        var have = Whole(mouse.ReadSettings());
        var want = have.Clone();
        void Take(bool usable, string what, Action set) { if (usable) set(); else skip($"{what} in the backup can't be used"); }

        var (min, max) = mouse.DpiRange;
        Take(Dpi.Count == 4 && Dpi.All(d => d >= min && d <= max && d % 50 == 0), "the DPI", () => want.Dpi = [.. Dpi]);
        Take(DpiColors.Count == 4, "the DPI colors", () => want.DpiColors = [.. DpiColors.Select(c => ColorUtil.Parse("#" + c.TrimStart('#')))]);
        Take(Stage is >= 1 and <= 4, "the DPI stage", () => want.ActiveStage = Stage);
        // With the Polling Rate Booster the mouse only reports its rate.
        if (PollingHz != have.PollingHz && mouse.Booster) skip("the polling rate can't be changed while the Polling Rate Booster is in use");
        else if (PollingHz != have.PollingHz) Take(PollingHz is 125 or 250 or 500 or 1000, "the polling rate", () => want.PollingHz = PollingHz);
        if (DebounceMs != have.DebounceMs) Take(Array.IndexOf(RogOmniMouse.DebounceTable, DebounceMs) >= 2, "the button response", () => want.DebounceMs = DebounceMs);
        Take(AngleTuning is >= -30 and <= 30, "the angle tuning", () => want.AngleTuning = AngleTuning);
        Take(Acceleration is >= 0 and <= 9 && Deceleration is >= 0 and <= 9, "the acceleration", () => (want.Acceleration, want.Deceleration) = (Acceleration, Deceleration));
        Take(RogOmniMouse.SleepTable.Any(t => t.Minutes == SleepMinutes), "the sleep time", () => want.SleepMinutes = SleepMinutes);
        Take(LowBatteryWarning is >= 0 and <= 50 && LowBatteryWarning % 10 == 0, "the low-battery warning", () => want.LowBatteryWarning = LowBatteryWarning);
        want.AngleSnapping = AngleSnapping;
        want.LiftOffHigh = LiftOffHigh;

        var haveButtons = mouse.ReadButtons();
        var changes = new Dictionary<int, MouseAction>();
        foreach (var b in Buttons)
        {
            // 0 is the left button, which always stays a left click.
            int slot = Array.FindIndex(RogOmniMouse.ButtonSlots, x => x.Name == b.Button);
            if (slot <= 0 || slot >= haveButtons.Length || (haveButtons[slot].Code == b.Code && haveButtons[slot].Type == b.Type)) continue;
            // Only what GearTray offers itself: anything else is another program's own (or not from a backup at all).
            if (MouseAction.All.FirstOrDefault(a => a.Code == b.Code && a.Type == b.Type) is { } action) changes[slot] = action;
            else skip($"{b.Button} does something GearTray doesn't know ({b.Type}:{b.Code:X2})");
        }

        bool wrote = !Same(want, have);
        if (wrote) mouse.ApplySettings(want, have);
        if (changes.Count > 0) { mouse.WriteButtons(changes); wrote = true; }
        if (Light is { } light && !keepLight && mouse.HasLighting)
        {
            var now = mouse.ReadCurrentLighting();
            var then = light.ToLighting();
            bool same = now.Mode == then.Mode && (then.Mode == MouseLightMode.Off
                || (now.Brightness == then.Brightness && (!MouseLighting.UsesColor.Contains(then.Mode) || now.Color.ToArgb() == then.Color.ToArgb())));
            if (!same) { mouse.ApplyLighting(then, persist: true); wrote = true; }
        }
        return wrote;
    }

    private static bool Same(MouseSettings a, MouseSettings b) =>
        a.Dpi.SequenceEqual(b.Dpi) && a.DpiColors.Select(c => c.ToArgb()).SequenceEqual(b.DpiColors.Select(c => c.ToArgb())) && a.ActiveStage == b.ActiveStage
        && a.PollingHz == b.PollingHz && a.DebounceMs == b.DebounceMs && a.AngleSnapping == b.AngleSnapping && a.AngleTuning == b.AngleTuning
        && a.Acceleration == b.Acceleration && a.Deceleration == b.Deceleration && a.LiftOffHigh == b.LiftOffHigh
        && a.SleepMinutes == b.SleepMinutes && a.LowBatteryWarning == b.LowBatteryWarning;
}

/// <summary>The headset's and base station's settings. Not the volume, which is where the dial happened to be.</summary>
public sealed class HeadsetBackup
{
    public DateTime ReadAt { get; set; }
    public NoiseMode Noise { get; set; }
    [Between(1, 10)] public int TransparencyLevel { get; set; } = 5;
    [Between(1, 10)] public int MicLedBrightness { get; set; } = 5;
    [Between(0, 6)] public int AutoOffIndex { get; set; }
    [Between(0, 3)] public int Sidetone { get; set; }
    [Between(1, 10)] public int MicVolume { get; set; } = 5;
    [Between(0, 18)] public int EqPreset { get; set; }
    /// <summary>The ten bands of the Custom preset as last seen in use (the base station tells only the preset in use), or empty.</summary>
    public List<double> CustomEq { get; set; } = [];
    [Between(1, 10)] public int OledBrightness { get; set; } = 5;
    [Between(0, 6)] public int DimTimerIndex { get; set; }
    public bool HomeScreenSimple { get; set; }
    public bool HighGain { get; set; }
    public bool LineOutStreamMix { get; set; }
    [Between(0, 100)] public int StreamMain { get; set; }
    [Between(0, 100)] public int StreamAux { get; set; }
    [Between(0, 100)] public int StreamMic { get; set; }
    public bool BluetoothAutoOn { get; set; }
    [Between(0, 2)] public int BluetoothCall { get; set; }
    public bool WirelessRange { get; set; }

    private const int Custom = 4;

    /// <param name="before">The backup before this one: its custom EQ is kept while another preset is in use.</param>
    public static HeadsetBackup Read(IHeadsetStore headset, HeadsetBackup? before) => From(Whole(headset.ReadState()), before);

    private static HeadsetState Whole(HeadsetState s) => s.Complete ? s : throw new TimeoutException("the base station didn't tell all of its settings");

    private static HeadsetBackup From(HeadsetState s, HeadsetBackup? before) => new()
    {
        ReadAt = DateTime.Now, Noise = s.Noise, TransparencyLevel = s.TransparencyLevel, MicLedBrightness = s.MicLedBrightness, AutoOffIndex = s.AutoOffIndex,
        Sidetone = s.Sidetone, MicVolume = s.MicVolume, EqPreset = s.EqPreset, CustomEq = s.EqPreset == Custom ? [.. s.EqBandsDb] : [.. before?.CustomEq ?? []],
        OledBrightness = s.OledBrightness, DimTimerIndex = s.DimTimerIndex, HomeScreenSimple = s.HomeScreenSimple, HighGain = s.HighGain,
        LineOutStreamMix = s.LineOutStreamMix, StreamMain = s.StreamMain, StreamAux = s.StreamAux, StreamMic = s.StreamMic,
        BluetoothAutoOn = s.BluetoothAutoOn, BluetoothCall = s.BluetoothCall, WirelessRange = s.WirelessRange,
    };

    private HeadsetState Over(HeadsetState have)
    {
        var s = have.Clone(); // the volume stays
        s.Noise = Noise; s.TransparencyLevel = TransparencyLevel; s.MicLedBrightness = MicLedBrightness; s.AutoOffIndex = AutoOffIndex;
        s.Sidetone = Sidetone; s.MicVolume = MicVolume; s.EqPreset = EqPreset; s.OledBrightness = OledBrightness; s.DimTimerIndex = DimTimerIndex;
        s.HomeScreenSimple = HomeScreenSimple; s.HighGain = HighGain; s.LineOutStreamMix = LineOutStreamMix;
        s.StreamMain = StreamMain; s.StreamAux = StreamAux; s.StreamMic = StreamMic;
        s.BluetoothAutoOn = BluetoothAutoOn; s.BluetoothCall = BluetoothCall; s.WirelessRange = WirelessRange;
        return s;
    }

    private bool HasCustomEq => CustomEq.Count == 10 && CustomEq.All(b => b is >= -10 and <= 10);

    /// <summary>What is different, a line each.</summary>
    public static List<string> Changes(HeadsetBackup now, HeadsetBackup then)
    {
        var changes = new List<string>();
        void Change(string what, object a, object b) { if (!a.Equals(b)) changes.Add($"{what}: {a} → {b}"); }
        string OnOff(bool on) => on ? "on" : "off";
        string Minutes(int[] table, int i) => i < 0 || i >= table.Length ? $"setting {i}" : table[i] == 0 ? "never" : $"{table[i]} min";
        string Preset(int i) => i >= 0 && i < ArctisNovaProWireless.EqPresetNames.Length ? ArctisNovaProWireless.EqPresetNames[i] : $"preset {i}";
        string Bands(List<double> eq) => string.Join(" ", eq.Select(b => b.ToString("+0.#;-0.#;0", System.Globalization.CultureInfo.InvariantCulture)));
        Change("noise control", now.Noise, then.Noise);
        Change("transparency level", now.TransparencyLevel, then.TransparencyLevel);
        Change("EQ preset", Preset(now.EqPreset), Preset(then.EqPreset));
        if (then.HasCustomEq && !now.CustomEq.SequenceEqual(then.CustomEq)) changes.Add($"custom EQ: {(now.CustomEq.Count == 10 ? Bands(now.CustomEq) : "not known")} → {Bands(then.CustomEq)}");
        Change("mic volume", now.MicVolume, then.MicVolume);
        Change("sidetone", now.Sidetone, then.Sidetone);
        Change("muted-mic light", now.MicLedBrightness, then.MicLedBrightness);
        Change("headphone gain", now.HighGain ? "high" : "low", then.HighGain ? "high" : "low");
        Change("line out", now.LineOutStreamMix ? "stream mix" : "ChatMix", then.LineOutStreamMix ? "stream mix" : "ChatMix");
        Change("stream mix (game, aux, mic)", $"{now.StreamMain}, {now.StreamAux}, {now.StreamMic}", $"{then.StreamMain}, {then.StreamAux}, {then.StreamMic}");
        Change("headset turns off after", Minutes(ArctisNovaProWireless.AutoOffMinutes, now.AutoOffIndex), Minutes(ArctisNovaProWireless.AutoOffMinutes, then.AutoOffIndex));
        Change("screen brightness", now.OledBrightness, then.OledBrightness);
        Change("screen dims after", Minutes(ArctisNovaProWireless.DimMinutes, now.DimTimerIndex), Minutes(ArctisNovaProWireless.DimMinutes, then.DimTimerIndex));
        Change("home screen", now.HomeScreenSimple ? "simple" : "detailed", then.HomeScreenSimple ? "simple" : "detailed");
        Change("Bluetooth at power-on", OnOff(now.BluetoothAutoOn), OnOff(then.BluetoothAutoOn));
        Change("during phone calls", now.BluetoothCall, then.BluetoothCall);
        Change("wireless mode", now.WirelessRange ? "range" : "speed", then.WirelessRange ? "range" : "speed");
        return changes;
    }

    /// <summary>Writes what differs, saved once at the end. The custom EQ goes in by way of its preset, also when another one ends up in use.</summary>
    /// <param name="known">The custom EQ the base station is known to hold already, or null.</param>
    public void Restore(IHeadsetStore headset, IReadOnlyList<double>? known)
    {
        var have = Whole(headset.ReadState());
        var want = Over(have);
        if (HasCustomEq && EqPreset == Custom) want.EqBandsDb = [.. CustomEq];
        else if (HasCustomEq && (known is null || !known.SequenceEqual(CustomEq)))
        {
            var custom = have.Clone();
            custom.EqPreset = Custom;
            custom.EqBandsDb = [.. CustomEq];
            headset.ApplyState(custom, have, save: false);
            have = custom; // the switch to the other preset, next, saves both
            want.EqBandsDb = [.. CustomEq];
        }
        headset.ApplyState(want, have);
    }
}
