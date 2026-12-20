using System.ComponentModel;
using GearTray.Hid;
using GearTray.Util;
using Microsoft.Win32;

namespace GearTray.Devices;

/// <summary>One reading of the pen. X and Y in tablet units (0…MaxX, 0…MaxY), pressure 0…MaxPressure.</summary>
public readonly record struct PenSample(bool InRange, bool Tip, bool LowerButton, bool UpperButton, int X, int Y, int Pressure, int Distance);

/// <summary>
/// Wacom Intuos (CTL-4100 / CTL-6100, the 2018 models, with or without Bluetooth) by USB cable, without Wacom's driver.
/// Windows then sees only the tablet's vendor collection (usage page 0xFF0D), so nothing moves the cursor until a program
/// reads it: GearTray reads its reports on a thread of their own and hands the pen to the PenDriver. In data mode 2
/// (feature report 2, which GearTray sets when it finds another mode) the tablet sends:
///   0x10 pen      [1] bit 0 tip, bit 1 lower side button, bit 2 upper side button, bit 5 in range;
///                 [2..4] X (24 bit), [5..7] Y, [8..9] pressure 0–4095, [16] hover distance 0–63
///   0x11 pad      [1] bits 0–3: the four ExpressKeys
///   0x13 battery  about once a second: [1] bits 0–6 percent, bit 7 charging
/// The layout is the tablet's own report descriptor; OpenTabletDriver (IntuosV2) and Linux's wacom driver read it the
/// same way. Bluetooth sends other reports (0x80/0x81 in Linux) and isn't supported.
/// </summary>
public sealed class WacomIntuos : GearDevice, IHasBattery
{
    private static readonly Dictionary<ushort, (string Model, int MaxX, int MaxY)> Models = new()
    {
        [0x0374] = ("Intuos S", 15200, 9500), [0x0375] = ("Intuos M", 21600, 13500),
        [0x0376] = ("Intuos BT S", 15200, 9500), [0x0378] = ("Intuos BT M", 21600, 13500),
    };
    /// <summary>Tablet units per millimetre on these models (Linux: WACOM_INTUOS_RES).</summary>
    private const int UnitsPerMm = 100;
    public const int MaxPressure = 4095;
    private const byte PenReport = 0x10, PadReport = 0x11, BatteryReport = 0x13, DataModeFeature = 0x02;

    /// <summary>
    /// May Attach switch the tablet to data mode 2 when it's in another? Set by the tray (and the --tablet command); off
    /// for the settings-window preview and the other commands, which only read.
    /// </summary>
    public static bool MaySetDataMode { get; set; }

    private HidConnection? _conn;
    private Thread? _reader;
    private volatile bool _stop;
    private volatile BatteryInfo? _battery;
    private long _batteryAt;

    public override string Name => "Wacom Intuos";
    public override DeviceKind Kind => DeviceKind.Tablet;
    public override bool Matches(ushort vid, ushort pid) => vid == 0x056A && Models.ContainsKey(pid);

    /// <summary>The pen's range in tablet units (from the report descriptor).</summary>
    public int MaxX { get; private set; } = 15200;
    public int MaxY { get; private set; } = 9500;
    /// <summary>The model, as the tablet names itself ("Intuos BT S").</summary>
    public string Model { get; private set; } = "Intuos";
    public string AreaText => $"{MaxX / (double)UnitsPerMm:0.#} × {MaxY / (double)UnitsPerMm:0.#} mm";
    /// <summary>Feature report 2 as read at Attach (2 = the mode GearTray reads), or null when unknown.</summary>
    public int? DataMode { get; private set; }

    /// <summary>The last pen reading (InRange false once it has left), and when it came (Environment.TickCount64).</summary>
    public PenSample LastPen { get; private set; }
    public long LastPenAt { get; private set; }
    /// <summary>The ExpressKeys held now: bit 0 is the first key.</summary>
    public int ExpressKeys { get; private set; }

    /// <summary>Every pen reading, on the tablet's reading thread. A last one with InRange false when the pen leaves.</summary>
    public event Action<PenSample>? Pen;
    /// <summary>On the reading thread, when the ExpressKeys held change.</summary>
    public event Action<int>? ExpressKeysChanged;
    /// <summary>On the reading thread, when the battery level or charging changed (also its first reading).</summary>
    public event Action? BatteryChanged;

    /// <summary>
    /// Wacom's own driver is installed (its tablet service is registered). It drives the pen itself, so GearTray
    /// doesn't: two drivers would move the cursor at once.
    /// </summary>
    public static bool WacomDriverInstalled
    {
        get
        {
            try
            {
                using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
                if (services is null) return false;
                foreach (var name in new[] { "WTabletServicePro", "WTabletServiceCon", "WTabletServiceISD" })
                {
                    using var key = services.OpenSubKey(name);
                    if (key is not null) return true;
                }
            }
            catch (Exception ex) { Log.Warn("Wacom driver check: " + ex.Message); }
            return false;
        }
    }

    public override void Attach(IReadOnlyList<HidDeviceInfo> interfaces, bool hotPlug)
    {
        Problem = null;
        var col = interfaces.FirstOrDefault(i => i.UsagePage == 0xFF0D && i.Usage == 0x0001 && i.InputLength >= 17);
        if (col is null)
        {
            Problem = WacomDriverInstalled ? "Wacom's driver has the tablet" : "the tablet's data channel wasn't found";
            return;
        }
        var known = Models.TryGetValue(col.ProductId, out var m) ? m : (Model: "Intuos", MaxX: 15200, MaxY: 9500);
        Model = col.Product.Length > 0 ? col.Product : known.Model;
        MaxX = HidEnumerator.InputLogicalMax(col, 0xFF0D, 0x0130) ?? known.MaxX;
        MaxY = HidEnumerator.InputLogicalMax(col, 0xFF0D, 0x0131) ?? known.MaxY;
        CheckDataMode(col);
        try { _conn = HidConnection.OpenReadWrite(col); }
        catch (Win32Exception ex)
        {
            Problem = WacomDriverInstalled ? "Wacom's driver has the tablet" : "the tablet can't be opened: " + ex.Message;
            return;
        }
        _battery = null;
        LastPen = default;
        ExpressKeys = 0;
        _stop = false;
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "GearTray tablet", Priority = ThreadPriority.AboveNormal };
        Detail = $"{Model} by USB cable";
        Connected = true;
        _reader.Start();
    }

    /// <summary>Reads the data mode and, when allowed, switches to mode 2 (live only: the tablet forgets it when unplugged).</summary>
    private void CheckDataMode(HidDeviceInfo col)
    {
        DataMode = null;
        if (col.FeatureLength < 2) return;
        try
        {
            using var f = HidConnection.OpenSync(col);
            int mode = f.GetFeature(DataModeFeature, 2)[1];
            DataMode = mode;
            if (mode == 2) return;
            if (!MaySetDataMode)
            {
                Log.Info($"{Name}: in data mode {mode} (GearTray running in the tray switches it to 2)");
                return;
            }
            f.SetFeature([DataModeFeature, 2]);
            DataMode = f.GetFeature(DataModeFeature, 2)[1];
            Log.Info($"{Name}: data mode {mode} -> {DataMode}");
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            Log.Warn($"{Name}: data mode: {ex.Message}");
        }
    }

    public override void Detach()
    {
        _stop = true;
        if (_reader is { } t && t != Thread.CurrentThread && !t.Join(1500)) Log.Warn($"{Name}: the reading thread didn't stop");
        _reader = null;
        _conn?.Dispose();
        _conn = null;
        _battery = null;
        DataMode = null;
        base.Detach();
    }

    /// <summary>The last battery report (they come about once a second), or null when none came in the last 5 seconds.</summary>
    public BatteryInfo? ReadBattery() =>
        _battery is { } b && Environment.TickCount64 - Interlocked.Read(ref _batteryAt) < 5000 ? b : null;

    /// <summary>Decodes a pen report (report id 0x10, at least 17 bytes).</summary>
    public static PenSample ParsePen(ReadOnlySpan<byte> r)
    {
        byte f = r[1];
        return new PenSample(
            InRange: (f & 0x20) != 0, Tip: (f & 0x01) != 0, LowerButton: (f & 0x02) != 0, UpperButton: (f & 0x04) != 0,
            X: r[2] | r[3] << 8 | r[4] << 16, Y: r[5] | r[6] << 8 | r[7] << 16,
            Pressure: r[8] | r[9] << 8, Distance: r[16]);
    }

    private void ReadLoop()
    {
        var conn = _conn!;
        bool inRange = false;
        bool warned = false;
        try
        {
            while (!_stop)
            {
                var r = conn.Read(250);
                long now = Environment.TickCount64;
                if (r is { Length: >= 2 })
                {
                    switch (r[0])
                    {
                        case PenReport when r.Length >= 17:
                        {
                            var s = ParsePen(r);
                            if (!s.InRange && !inRange) break; // already out of range: nothing new
                            inRange = s.InRange;
                            Publish(s, now);
                            break;
                        }
                        case PadReport:
                        {
                            int keys = r[1] & 0x0F;
                            if (keys == ExpressKeys) break;
                            ExpressKeys = keys;
                            Raise(() => ExpressKeysChanged?.Invoke(keys));
                            break;
                        }
                        case BatteryReport:
                        {
                            var b = new BatteryInfo(Math.Min(r[1] & 0x7F, 100), (r[1] & 0x80) != 0);
                            var old = _battery;
                            _battery = b;
                            Interlocked.Exchange(ref _batteryAt, now);
                            if (old != b) Raise(() => BatteryChanged?.Invoke());
                            break;
                        }
                    }
                }
                // No pen report for a second while in range (the pen left without a last report, or the tablet went
                // quiet): count it as gone, so no mouse button stays held down.
                if (inRange && now - LastPenAt > 1000)
                {
                    inRange = false;
                    Publish(default, now);
                }
            }
        }
        catch (Exception ex)
        {
            // Unplugged (or a USB reset): HidConnection has told the device manager, whose rescan detaches or reopens.
            if (!_stop) Log.Warn($"{Name}: reading stopped: {ex.Message}");
        }
        finally
        {
            if (inRange) Publish(default, Environment.TickCount64); // let go of everything the pen held
        }

        void Raise(Action a)
        {
            try { a(); }
            catch (Exception ex)
            {
                if (warned) return;
                warned = true;
                Log.Error($"{Name}: handling a report", ex);
            }
        }

        void Publish(PenSample s, long at)
        {
            LastPen = s;
            LastPenAt = at;
            Raise(() => Pen?.Invoke(s));
        }
    }
}
