using System.Runtime.InteropServices;
using GearTray.Devices;
using GearTray.Effects;

namespace GearTray.Util;

/// <summary>The parts of Windows' Core Audio that GearTray uses.</summary>
internal static class CoreAudio
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorClass { }

    public static IMMDeviceEnumerator Enumerator() => (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();

    public const int Render = 0, Active = 1;
    /// <summary>What a program asks for: "the default output" for sounds, for music and games, or for calls.</summary>
    public const int Console = 0, Multimedia = 1, Communications = 2;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PropertyKey { public Guid Set; public int Id; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Text;
    }

    [DllImport("ole32.dll")] public static extern int PropVariantClear(ref PropVariant value);

    /// <summary>
    /// How Windows' own Sound settings change the default output. Microsoft doesn't document it, and offers programs no
    /// other way; SoundSwitch, EarTrumpet and others use it. Only SetDefaultEndpoint is called; the rest hold its place.
    /// </summary>
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPolicyConfig
    {
        void _GetMixFormat(); void _GetDeviceFormat(); void _ResetDeviceFormat(); void _SetDeviceFormat(); void _GetProcessingPeriod();
        void _SetProcessingPeriod(); void _GetShareMode(); void _SetShareMode(); void _GetPropertyValue(); void _SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
    }

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigClass { }

    public static IPolicyConfig Policy() => (IPolicyConfig)new PolicyConfigClass();
}

/// <summary>One of the PC's sound outputs, as Windows' Sound settings name it.</summary>
public sealed record SoundOutput(string Id, string Name);

/// <summary>The PC's sound outputs and which of them is the default.</summary>
internal static class SoundOutputs
{
    /// <summary>The outputs Windows can use now.</summary>
    public static List<SoundOutput> List()
    {
        Marshal.ThrowExceptionForHR(CoreAudio.Enumerator().EnumAudioEndpoints(CoreAudio.Render, CoreAudio.Active, out var devices));
        Marshal.ThrowExceptionForHR(devices.GetCount(out int count));
        var list = new List<SoundOutput>();
        for (int i = 0; i < count; i++)
            if (devices.Item(i, out var device) >= 0 && device.GetId(out string id) >= 0) list.Add(new(id, Name(device) ?? "Sound output"));
        return list;
    }

    private static string? Name(CoreAudio.IMMDevice device)
    {
        if (device.OpenPropertyStore(0 /* read */, out var store) < 0) return null;
        var friendlyName = new CoreAudio.PropertyKey { Set = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
        if (store.GetValue(ref friendlyName, out var value) < 0) return null;
        try { return value.Type == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.Text) : null; }
        finally { CoreAudio.PropVariantClear(ref value); }
    }

    /// <summary>The default output for one kind of sound (CoreAudio.Multimedia…), or null when there's none.</summary>
    public static string? Default(int role) =>
        CoreAudio.Enumerator().GetDefaultAudioEndpoint(CoreAudio.Render, role, out var device) >= 0 && device.GetId(out string id) >= 0 ? id : null;

    public static void SetDefault(string id, int role) => Marshal.ThrowExceptionForHR(CoreAudio.Policy().SetDefaultEndpoint(id, role));

    /// <summary>Everything that plays on one output by default moves to another; what is set to a third one stays.</summary>
    /// <returns>Whether anything moved.</returns>
    public static bool Move(string from, string to)
    {
        bool moved = false;
        foreach (int role in new[] { CoreAudio.Console, CoreAudio.Multimedia, CoreAudio.Communications })
        {
            if (Default(role) != from) continue;
            SetDefault(to, role);
            moved = true;
        }
        return moved;
    }

    /// <summary>
    /// The output the settings mean: by its id, or by its name when that id is gone (Windows gives a device a new id on
    /// another USB port). Null when it isn't there now.
    /// </summary>
    public static SoundOutput? Find(IReadOnlyList<SoundOutput> outputs, string id, string name) =>
        id.Length == 0 ? null : outputs.FirstOrDefault(o => o.Id == id) ?? outputs.FirstOrDefault(o => o.Name == name);
}

/// <summary>
/// Whether the headset is on, from readings every few seconds: "on" counts at once, "off" only after ten seconds, so that
/// swapping its battery isn't turning it off.
/// </summary>
/// <param name="last">What it was when last seen, also by the GearTray before this one; null: never seen.</param>
internal sealed class HeadsetPresence(bool? last)
{
    public const int OffAfterMs = 10_000;
    private long? _offSince;

    /// <returns>True or false when it has been turned on or off since, null while nothing changed.</returns>
    public bool? Seen(bool on, long now)
    {
        if (on || last is null)
        {
            _offSince = null;
            if (last == on) return null;
            bool first = last is null;
            last = on;
            return first ? null : on; // the first time ever there's nothing to compare with
        }
        if (last == false) return null;
        _offSince ??= now;
        if (now - _offSince < OffAfterMs) return null;
        _offSince = null;
        last = false;
        return false;
    }

    public bool? Last => last;
}

/// <summary>
/// Sound follows the headset: turned on, what plays on the other chosen output moves to the headset; turned off, it moves
/// away again (the base station stays an output whether the headset is on or not, so Windows itself doesn't switch). It
/// acts only at those moments, so an output picked by hand stays until then.
/// </summary>
internal sealed class HeadsetSound : IDisposable
{
    private const int PollMs = 3000;
    private readonly DeviceManager _devices;
    private readonly BaseStationScreen _screen;
    private readonly Func<HeadsetSoundSettings> _settings;
    private readonly Action<bool> _remember;
    private readonly Lock _gate = new();
    private HeadsetPresence? _presence;
    private System.Threading.Timer? _timer;
    private int _reading;

    /// <summary>Why the last switch didn't work, for the Headset tab; null when it did.</summary>
    public string? Problem { get; private set; }

    /// <param name="screen">Reads the headset every 3 s while it's on; only without it this asks itself.</param>
    /// <param name="remember">Keeps whether the headset is on in the settings, for the next start.</param>
    public HeadsetSound(DeviceManager devices, BaseStationScreen screen, Func<HeadsetSoundSettings> settings, Action<bool> remember)
    {
        _devices = devices;
        _screen = screen;
        _settings = settings;
        _remember = remember;
        _screen.HeadsetSeen += Seen;
    }

    /// <summary>Start or stop following, per the settings.</summary>
    public void Apply()
    {
        bool on = _settings().Follow;
        lock (_gate)
        {
            if (on == _presence is not null) return;
            _presence = on ? new HeadsetPresence(_settings().WasOn) : null;
            Problem = null;
            _timer?.Dispose();
            _timer = on ? new System.Threading.Timer(_ => Read(), null, 1000, PollMs) : null;
        }
        Log.Info($"Sound follows the headset: {(on ? "on" : "off")}");
    }

    private void Read()
    {
        if (_screen.ReadsHeadset || Interlocked.Exchange(ref _reading, 1) == 1) return;
        _ = _devices.RunAsync(() =>
        {
            try
            {
                if (_devices.Get<ArctisNovaProWireless>() is { Connected: true } h) Seen(h.ReadStatus().HeadsetOnline);
            }
            catch (Exception) { } // a reading that failed says nothing about the headset; the status refresh logs it
            finally { Volatile.Write(ref _reading, 0); }
        });
    }

    /// <summary>A reading of the headset (on the device thread, which mustn't wait for Windows' sound).</summary>
    private void Seen(bool on)
    {
        bool? turned;
        lock (_gate)
        {
            if (_presence is null) return;
            bool? before = _presence.Last;
            turned = _presence.Seen(on, Environment.TickCount64);
            if (_presence.Last != before && _presence.Last is bool now) _remember(now);
        }
        if (turned is bool to) _ = Task.Run(() => Switch(to));
    }

    private void Switch(bool headsetOn)
    {
        try
        {
            var s = _settings();
            var outputs = SoundOutputs.List();
            var (from, to) = Route(outputs, s, headsetOn);
            if (from is null || to is null)
            {
                Log.Info($"The headset was turned {(headsetOn ? "on" : "off")}: sound stays where it is (an output chosen for it isn't there)");
                return;
            }
            bool moved = SoundOutputs.Move(from.Id, to.Id);
            Problem = null;
            Log.Info($"The headset was turned {(headsetOn ? "on" : "off")}: {(moved ? $"sound moved to {to.Name}" : "sound stays, it plays on another output")}");
        }
        catch (Exception ex)
        {
            Problem = ex.Message;
            Log.Warn($"Sound follows the headset: Windows didn't switch the output ({ex.Message})");
        }
    }

    /// <summary>From which output to which. Null for one that isn't there, and for both when they're the same.</summary>
    internal static (SoundOutput? From, SoundOutput? To) Route(IReadOnlyList<SoundOutput> outputs, HeadsetSoundSettings s, bool headsetOn)
    {
        var on = SoundOutputs.Find(outputs, s.OnId, s.OnName);
        var off = SoundOutputs.Find(outputs, s.OffId, s.OffName);
        if (on is not null && on == off) return (null, null);
        return headsetOn ? (off, on) : (on, off);
    }

    public void Dispose()
    {
        _screen.HeadsetSeen -= Seen;
        lock (_gate)
        {
            _presence = null;
            _timer?.Dispose();
            _timer = null;
        }
    }
}
