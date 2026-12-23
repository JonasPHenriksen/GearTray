using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GearTray.Util;

/// <summary>
/// Turns monitors on and off through the Windows display configuration API (what Settings → Display and Win+P use).
/// ShowNumbers() is what the screen keys use: screens are numbered left to right as they're arranged in Windows,
/// and any set of them can be shown together. Switch() is the older "one screen at a time, the next on each press".
/// </summary>
public static unsafe class Displays
{
    /// <param name="Id">Windows' device path for this monitor on this output (stable across restarts).</param>
    /// <param name="X">Desktop position and size (as shown, so an upright screen is taller than wide), only while it's on.</param>
    public sealed record Monitor(string Name, bool Active, LUID Adapter, uint TargetId, double Hz,
                                 string Id = "", int X = 0, int Y = 0, int Width = 0, int Height = 0);

    [StructLayout(LayoutKind.Sequential)]
    public struct LUID { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathSource { public LUID Adapter; public uint Id, ModeIdx, Status; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTarget
    {
        public LUID Adapter;
        public uint Id, ModeIdx;
        public int Output, Rotation, Scaling;
        public uint RefreshNum, RefreshDen;
        public int ScanLine, Available;
        public uint Status;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo { public PathSource Source; public PathTarget Target; public uint Flags; }

    /// <summary>A source mode's Data: width, height, pixel format, x, y (as ints). Width and height are before rotation.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ModeInfo { public int Type; public uint Id; public LUID Adapter; public fixed byte Data[48]; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public int Type;
        public uint Size;
        public LUID Adapter;
        public uint Id, Flags;
        public int Output;
        public ushort Manufacturer, Product;
        public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }

    private const uint QDC_ALL_PATHS = 1, QDC_ONLY_ACTIVE_PATHS = 2, PATH_ACTIVE = 1, INVALID = 0xFFFFFFFF;
    private const int MODE_SOURCE = 1;
    private const uint SDC_TOPOLOGY_EXTEND = 0x4, SDC_TOPOLOGY_SUPPLIED = 0x10, SDC_USE_SUPPLIED = 0x20, SDC_APPLY = 0x80, SDC_SAVE = 0x200,
                       SDC_ALLOW_CHANGES = 0x400, SDC_ALLOW_PATH_ORDER_CHANGES = 0x2000;

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PathInfo[] paths, ref uint numModes, [Out] ModeInfo[] modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int SetDisplayConfig(uint numPaths, [In] PathInfo[]? paths, uint numModes, [In] ModeInfo[]? modes, uint flags);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref TargetName info);

    private static (PathInfo[] Paths, ModeInfo[] Modes) Query(uint flags)
    {
        for (int attempt = 0; ; attempt++)
        {
            int err = GetDisplayConfigBufferSizes(flags, out uint np, out uint nm);
            if (err != 0) throw new InvalidOperationException($"GetDisplayConfigBufferSizes failed ({err})");
            var paths = new PathInfo[np];
            var modes = new ModeInfo[nm];
            err = QueryDisplayConfig(flags, ref np, paths, ref nm, modes, IntPtr.Zero);
            if (err == 0) return (paths[..(int)np], modes[..(int)nm]);
            if (err != 122 /* ERROR_INSUFFICIENT_BUFFER: a monitor came or went */ || attempt > 3)
                throw new InvalidOperationException($"QueryDisplayConfig failed ({err})");
        }
    }

    private static (string Name, string Id) NameOf(LUID adapter, uint target)
    {
        var n = new TargetName { Type = 2 /* GET_TARGET_NAME */, Size = (uint)Marshal.SizeOf<TargetName>(), Adapter = adapter, Id = target };
        bool ok = DisplayConfigGetDeviceInfo(ref n) == 0;
        return (ok && !string.IsNullOrWhiteSpace(n.FriendlyName) ? n.FriendlyName : $"Screen {target}", ok ? n.DevicePath ?? "" : "");
    }

    private static bool Same(LUID a, LUID b) => a.Low == b.Low && a.High == b.High;
    private static bool Same(Monitor a, Monitor b) => Same(a.Adapter, b.Adapter) && a.TargetId == b.TargetId;
    private static bool Drives(PathInfo p, Monitor m) => Same(p.Target.Adapter, m.Adapter) && p.Target.Id == m.TargetId;
    private static bool Upright(PathInfo p) => p.Target.Rotation is 2 or 4; // 90° or 270°

    /// <summary>The desktop rectangle of a path's source (x, y, width, height as shown); null without a source mode.</summary>
    private static (int X, int Y, int W, int H)? SourceRect(PathInfo p, ModeInfo[] modes)
    {
        uint idx = p.Source.ModeIdx;
        if (idx >= modes.Length || modes[idx].Type != MODE_SOURCE) return null;
        var m = modes[idx];
        int* d = (int*)m.Data;
        return Upright(p) ? (d[3], d[4], d[1], d[0]) : (d[3], d[4], d[0], d[1]);
    }

    private static void MoveSource(ModeInfo[] modes, uint idx, int x, int y)
    {
        fixed (ModeInfo* m = &modes[idx])
        {
            int* d = (int*)m->Data;
            d[3] = x;
            d[4] = y;
        }
    }

    /// <summary>Connected monitors in a fixed order (by graphics card output), with whether each is showing the desktop.</summary>
    public static List<Monitor> List()
    {
        var (paths, modes) = Query(QDC_ALL_PATHS);
        var list = new List<Monitor>();
        foreach (var p in paths.Where(p => p.Target.Available != 0))
        {
            if (list.Any(m => Same(m.Adapter, p.Target.Adapter) && m.TargetId == p.Target.Id)) continue;
            var on = paths.FirstOrDefault(q => (q.Flags & PATH_ACTIVE) != 0 && Same(q.Target.Adapter, p.Target.Adapter) && q.Target.Id == p.Target.Id);
            bool active = (on.Flags & PATH_ACTIVE) != 0;
            double hz = active && on.Target.RefreshDen != 0 ? (double)on.Target.RefreshNum / on.Target.RefreshDen : 0;
            var rect = active ? SourceRect(on, modes) : null;
            var (name, id) = NameOf(p.Target.Adapter, p.Target.Id);
            list.Add(new Monitor(name, active, p.Target.Adapter, p.Target.Id, hz, id,
                                 rect?.X ?? 0, rect?.Y ?? 0, rect?.W ?? 0, rect?.H ?? 0));
        }
        return list.OrderBy(m => m.Adapter.High).ThenBy(m => m.Adapter.Low).ThenBy(m => m.TargetId).ToList();
    }

    // ---------- refresh rate, HDR and graphics scheduling (the PC tab) ----------

    /// <summary>A screen in use.</summary>
    /// <param name="Key">The same for this screen on this output across restarts.</param>
    /// <param name="Device">Windows' name for the desktop on it (\\.\DISPLAY1), which can change.</param>
    /// <param name="Rates">The refresh rates it offers at its resolution, highest first.</param>
    /// <param name="Hdr">Null: it has none.</param>
    public sealed record ScreenInfo(string Name, string Key, string Device, int Width, int Height, int Hz, IReadOnlyList<int> Rates, bool Main, bool? Hdr, LUID Adapter = default, uint TargetId = 0);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceName
    {
        public int Type;
        public uint Size;
        public LUID Adapter;
        public uint Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref SourceName info);

    /// <summary>
    /// Type 15 (Windows 11 24H2 and later, 36 bytes) or the older 9 (the first 32). Bits of Value in 15: 4 HDR is
    /// possible, 5 it's switched on; in 9: 0 possible, 1 on.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ColorInfo { public int Type; public uint Size; public LUID Adapter; public uint Id, Value; public int Encoding; public uint Bits; public int Mode; }
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref ColorInfo info);
    [StructLayout(LayoutKind.Sequential)]
    private struct ColorState { public int Type; public uint Size; public LUID Adapter; public uint Id, On; }
    [DllImport("user32.dll")] private static extern int DisplayConfigSetDeviceInfo(ref ColorState state);

    private static bool? ReadHdr(LUID adapter, uint target, out bool older)
    {
        older = false;
        var info = new ColorInfo { Type = 15, Size = 36, Adapter = adapter, Id = target };
        if (DisplayConfigGetDeviceInfo(ref info) == 0) return (info.Value & 0x10) != 0 ? (info.Value & 0x20) != 0 : null;
        older = true;
        info = new ColorInfo { Type = 9, Size = 32, Adapter = adapter, Id = target };
        return DisplayConfigGetDeviceInfo(ref info) == 0 && (info.Value & 1) != 0 ? (info.Value & 2) != 0 : null;
    }

    public static void SetHdr(ScreenInfo screen, bool on)
    {
        if (ReadHdr(screen.Adapter, screen.TargetId, out bool older) is null) throw new InvalidOperationException("the screen has no HDR");
        var state = new ColorState { Type = older ? 10 : 16, Size = (uint)sizeof(ColorState), Adapter = screen.Adapter, Id = screen.TargetId, On = on ? 1u : 0 };
        int err = DisplayConfigSetDeviceInfo(ref state);
        if (err != 0) throw new System.ComponentModel.Win32Exception(err);
        for (int i = 0; i < 20 && ReadHdr(screen.Adapter, screen.TargetId, out _) != on; i++) Thread.Sleep(100); // it takes a moment
    }

    /// <summary>DEVMODEW, only what's used here.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct Mode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(168)] public uint Bits;
        [FieldOffset(172)] public uint Width;
        [FieldOffset(176)] public uint Height;
        [FieldOffset(180)] public uint Flags;
        [FieldOffset(184)] public uint Hz;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsExW(string device, int index, Mode* mode, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsExW(string device, Mode* mode, IntPtr window, uint flags, IntPtr param);
    private const int ENUM_CURRENT_SETTINGS = -1;
    private const uint DM_PELSWIDTH = 0x80000, DM_PELSHEIGHT = 0x100000, DM_DISPLAYFREQUENCY = 0x400000, DM_INTERLACED = 2;
    private const uint CDS_UPDATEREGISTRY = 1, CDS_TEST = 2;

    private static Mode? Current(string device)
    {
        var mode = new Mode { Size = (ushort)sizeof(Mode) };
        return EnumDisplaySettingsExW(device, ENUM_CURRENT_SETTINGS, &mode, 0) ? mode : null;
    }

    /// <summary>The screens showing the desktop, left to right.</summary>
    public static List<ScreenInfo> Screens()
    {
        var (paths, modes) = Query(QDC_ONLY_ACTIVE_PATHS);
        var list = new List<(int X, int Y, ScreenInfo Info)>();
        foreach (var p in paths)
        {
            var source = new SourceName { Type = 1, Size = (uint)Marshal.SizeOf<SourceName>(), Adapter = p.Source.Adapter, Id = p.Source.Id };
            if (DisplayConfigGetDeviceInfo(ref source) != 0 || Current(source.Device) is not { } now) continue;
            var rates = new SortedSet<int>();
            var mode = new Mode { Size = (ushort)sizeof(Mode) };
            for (int i = 0; EnumDisplaySettingsExW(source.Device, i, &mode, 0); i++)
                if (mode.Width == now.Width && mode.Height == now.Height && mode.Bits == now.Bits && (mode.Flags & DM_INTERLACED) == 0 && mode.Hz > 1) rates.Add((int)mode.Hz);
            var (offered, hz) = Rates(rates, (int)now.Hz);
            var (name, id) = NameOf(p.Target.Adapter, p.Target.Id);
            var rect = SourceRect(p, modes) ?? default;
            list.Add((rect.X, rect.Y, new ScreenInfo(name, id.Length > 0 ? id : name, source.Device, (int)now.Width, (int)now.Height, hz, offered,
                rect.X == 0 && rect.Y == 0, ReadHdr(p.Target.Adapter, p.Target.Id, out _), p.Target.Adapter, p.Target.Id)));
        }
        return [.. list.OrderBy(s => s.X).ThenBy(s => s.Y).Select(s => s.Info)];
    }

    /// <summary>
    /// The rates to offer, highest first, and the one it has. Windows lists a rate like 59.95 Hz twice, as 59 and 60, and
    /// calls it either: it's 60 here, once.
    /// </summary>
    internal static (List<int> Offered, int Now) Rates(IEnumerable<int> listed, int now)
    {
        var all = new SortedSet<int>(listed) { now };
        return ([.. all.Where(r => !all.Contains(r + 1)).Reverse()], all.Contains(now + 1) ? now + 1 : now);
    }

    public static ScreenInfo? Find(string key) => Screens().FirstOrDefault(s => s.Key == key);

    /// <summary>
    /// Sets the refresh rate at the present resolution. Not saved, Windows goes back to the old one by itself at the next
    /// change or sign-in, so a rate the screen can't show doesn't outlast a restart.
    /// </summary>
    public static void SetRate(string device, int hz, bool save)
    {
        var mode = Current(device) ?? throw new InvalidOperationException("the screen isn't on now");
        mode.Hz = (uint)hz;
        mode.Fields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;
        int result = ChangeDisplaySettingsExW(device, &mode, IntPtr.Zero, CDS_TEST, IntPtr.Zero);
        if (result == 0) result = ChangeDisplaySettingsExW(device, &mode, IntPtr.Zero, save ? CDS_UPDATEREGISTRY : 0, IntPtr.Zero);
        if (result != 0) throw new InvalidOperationException($"Windows says the screen can't do {hz} Hz now ({result})");
    }

    [StructLayout(LayoutKind.Sequential)] private struct OpenAdapter { public LUID Adapter; public uint Handle; }
    [StructLayout(LayoutKind.Sequential)] private struct QueryAdapter { public uint Handle; public int Type; public void* Data; public uint Size; }
    [DllImport("gdi32.dll")] private static extern int D3DKMTOpenAdapterFromLuid(OpenAdapter* open);
    [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(QueryAdapter* query);
    [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(uint* handle);

    /// <summary>
    /// Hardware-accelerated GPU scheduling on the main screen's graphics card, as its driver runs with it now. Null: the
    /// card has none, or Windows doesn't say.
    /// </summary>
    public static bool? GpuScheduling()
    {
        if (Screens().OrderByDescending(s => s.Main).FirstOrDefault() is not { } screen) return null;
        var open = new OpenAdapter { Adapter = screen.Adapter };
        if (D3DKMTOpenAdapterFromLuid(&open) != 0) return null;
        try
        {
            uint caps = 0; // D3DKMT_WDDM_2_7_CAPS: bit 0 supported, bit 1 on
            var query = new QueryAdapter { Handle = open.Handle, Type = 70 /* KMTQAITYPE_WDDM_2_7_CAPS */, Data = &caps, Size = sizeof(uint) };
            return D3DKMTQueryAdapterInfo(&query) == 0 && (caps & 1) != 0 ? (caps & 2) != 0 : null;
        }
        finally { D3DKMTCloseAdapter(&open.Handle); }
    }

    // ---------- what's remembered: numbering left to right, and the whole layout ----------

    /// <summary>
    /// Kept in Data\screen-order.txt: the screens left to right, the whole layout (every screen on), and which
    /// sets of screens have been made from that layout since it was learned.
    /// </summary>
    private sealed class Memory
    {
        public List<string> Order = [];
        public string Layout = "";
        public HashSet<string> Made = [];
    }

    private static string MemoryFile => Path.Combine(Elevation.DataDir, "screen-order.txt");
    private static Memory? _memory;
    private static readonly Lock _memoryLock = new();

    private static Memory Mem()
    {
        lock (_memoryLock)
        {
            if (_memory is { } m) return m;
            m = new Memory();
            try
            {
                if (File.Exists(MemoryFile))
                    foreach (var line in File.ReadAllLines(MemoryFile))
                    {
                        int sp = line.IndexOf(' ');
                        if (sp < 0) continue;
                        string what = line[..sp], value = line[(sp + 1)..];
                        if (what == "order") m.Order.Add(value);
                        else if (what == "layout") m.Layout = value;
                        else if (what == "made") m.Made.Add(value);
                    }
            }
            catch (Exception ex) { Log.Warn($"Couldn't read the remembered screen order: {ex.Message}"); }
            return _memory = m;
        }
    }

    private static void SaveMem()
    {
        var m = Mem();
        var lines = m.Order.Select(k => "order " + k).Append("layout " + m.Layout).Concat(m.Made.Select(s => "made " + s));
        try { File.WriteAllLines(MemoryFile, lines); }
        catch (Exception ex) { Log.Warn($"Couldn't remember the screen order: {ex.Message}"); }
    }

    private static string Key(Monitor m) => m.Id.Length > 0 ? m.Id : m.Name;
    private static string SetKey(IEnumerable<Monitor> ms) => string.Join("|", ms.Select(Key).Order());
    private static string LayoutOf(IEnumerable<Monitor> all) =>
        string.Join(";", all.OrderBy(Key).Select(m => FormattableString.Invariant($"{Key(m)}@{m.X},{m.Y},{m.Width}x{m.Height}")));

    /// <summary>
    /// Screen 1, 2, 3… (index 0, 1, 2…), left to right; null where that screen isn't connected now. While every
    /// connected screen is on (and no fewer than last time), the order is their place on the desktop, and it's
    /// learned; otherwise the order learned the last time they were all on, so a screen keeps its number while
    /// another is unplugged. Screens never seen all on together go last.
    /// </summary>
    internal static Monitor?[] Slots(List<Monitor> connected, string[] remembered, out bool learned)
    {
        learned = connected.Count >= 2 && connected.All(m => m.Active) && connected.Count >= remembered.Length;
        if (learned) return [.. connected.OrderBy(m => m.X).ThenBy(m => m.Y)];
        var slots = remembered.Select(k => connected.FirstOrDefault(m => Key(m) == k)).ToList();
        slots.AddRange(connected.Where(m => !remembered.Contains(Key(m))));
        return [.. slots];
    }

    /// <summary>With every screen on: learns their order and the layout (a new layout forgets the sets made from the old one).</summary>
    private static void Learn(List<Monitor> connected)
    {
        var m = Mem();
        var slots = Slots(connected, [.. m.Order], out bool learned);
        if (!learned) return;
        bool changed = false;
        var keys = slots.Select(s => Key(s!)).ToList();
        if (!keys.SequenceEqual(m.Order))
        {
            m.Order = keys;
            changed = true;
            Log.Info("Screen numbers, left to right: " + Describe(slots.OfType<Monitor>()));
        }
        string layout = LayoutOf(connected);
        if (layout != m.Layout)
        {
            m.Layout = layout;
            m.Made.Clear();
            changed = true;
            Log.Info("Screen layout learned: " + string.Join(", ", connected.OrderBy(s => s.X).Select(Placed)));
        }
        if (changed) SaveMem();
    }

    private static string Placed(Monitor m) => FormattableString.Invariant($"{m.Name} at {m.X},{m.Y} {m.Width}x{m.Height}");

    /// <summary>The screens by number (index 0 is screen 1); null where that screen isn't connected.</summary>
    public static Monitor?[] Numbered()
    {
        var connected = List();
        Learn(connected);
        return Slots(connected, [.. Mem().Order], out _);
    }

    /// <summary>The same for showing in the settings window: nothing is learned or written.</summary>
    public static Monitor?[] NumberedNow() => Slots(List(), [.. Mem().Order], out _);

    /// <summary>
    /// What to go back to when nobody answers "Keep this screen?", or null when there's nothing to ask. Soon after an
    /// earlier switch that also changed every screen, that's the screens from before the earlier one: pressing the next
    /// key in the dark isn't a sign that the screen in between could be seen. And once one of those is showing again,
    /// there's nothing to ask.
    /// </summary>
    /// <param name="askedBefore">The screens before the earlier switch, or null when there was none lately.</param>
    internal static IReadOnlyList<Monitor>? WayBack(IReadOnlyList<Monitor> now, IReadOnlyList<Monitor> before, IReadOnlyList<Monitor>? askedBefore)
    {
        var back = askedBefore ?? before;
        return back.Any(b => now.Any(n => Same(n, b))) ? null : back;
    }

    public static string Describe(IEnumerable<Monitor> monitors) => string.Join(" + ", monitors.Select(m => m.Name));

    // ---------- switching ----------

    /// <summary>
    /// Raised (on the switching thread) after the screen keys turned off every screen that was on: the screens now
    /// showing and the ones before. The tray asks there whether to keep them and goes back by itself if nobody answers
    /// (a monitor that's switched off would otherwise leave every screen dark).
    /// </summary>
    public static event Action<IReadOnlyList<Monitor>, IReadOnlyList<Monitor>>? Switched;

    /// <summary>
    /// Shows exactly these screens (numbered left to right, from 1), all others off. Numbers with no screen connected
    /// are left out. Returns false when Windows didn't end up showing them or none of the screens is there.
    /// </summary>
    public static bool ShowNumbers(IReadOnlyCollection<int> numbers)
    {
        var slots = Numbered();
        Monitor? At(int n) => n >= 1 && n <= slots.Length ? slots[n - 1] : null;
        var want = numbers.Distinct().Order().Select(At).OfType<Monitor>().ToList();
        var absent = numbers.Where(n => At(n) is null).ToList();
        if (absent.Count > 0) Log.Info($"Screen keys: screen {string.Join(" and ", absent)} isn't connected");
        if (want.Count == 0) return false;
        var before = slots.OfType<Monitor>().Where(m => m.Active).ToList();
        Switching?.Invoke();
        try { return ShowSet(want); }
        finally { SwitchDone?.Invoke(); AskIfAllChanged(before); } // also when it failed with an error: something may have changed all the same
    }

    /// <summary>
    /// Raised (on the switching thread) before GearTray turns screens on or off, and once they are: to keep each screen's
    /// refresh rate. The handlers don't throw.
    /// </summary>
    public static event Action? Switching, SwitchDone;

    /// <summary>
    /// Raises Switched by what is really showing now, not by whether the switch counted as a success: a switch that
    /// failed halfway can still have turned off every screen that was on, and then the user needs the way back too.
    /// </summary>
    private static void AskIfAllChanged(List<Monitor> before)
    {
        if (before.Count == 0) return;
        List<Monitor> now;
        for (int attempt = 1; ; attempt++)
        {
            // Windows can refuse this for a moment while screens change (or the lock screen is up). Without the answer
            // nobody would be asked, and a dark screen would stay: so not after one try.
            try { now = List().Where(m => m.Active).ToList(); break; }
            catch (Exception ex)
            {
                if (attempt < 10) { Thread.Sleep(500); continue; }
                Log.Warn($"Screen switch: couldn't read which screens are on: {ex.Message}");
                return;
            }
        }
        if (now.Count > 0 && !before.Any(b => now.Any(n => Same(n, b)))) Switched?.Invoke(now, before);
    }

    /// <summary>Shows only the next connected monitor (after the first one now on). Returns its name, or null if there is nothing to switch to.</summary>
    public static string? Switch()
    {
        var monitors = List();
        if (monitors.Count < 2) return null;
        int current = monitors.FindIndex(m => m.Active);
        var next = monitors[(current + 1) % monitors.Count];
        Switching?.Invoke();
        try { return Show(next) ? next.Name : null; }
        finally { SwitchDone?.Invoke(); AskIfAllChanged(monitors.Where(m => m.Active).ToList()); }
    }

    /// <summary>
    /// Goes back to these screens (the tray's "Keep this screen?" switch-back). If that fails, every screen is turned
    /// on instead, so nobody is left looking at a dark or switched-off monitor.
    /// </summary>
    public static bool Restore(IReadOnlyList<Monitor> before)
    {
        string why = "failed";
        try { if (ShowSet(before)) { SwitchDone?.Invoke(); return true; } }
        catch (InvalidOperationException ex) { why = $"failed ({ex.Message})"; }
        Log.Warn($"Screen switch: going back to {Describe(before)} {why}, turning every screen on instead");
        return ShowAll(fallback: true);
    }

    /// <summary>Shows the desktop on every connected monitor, as last set up in Windows for all of them.</summary>
    /// <param name="fallback">Part of another switch, which has said that it starts.</param>
    public static bool ShowAll(bool fallback = false)
    {
        if (!fallback) Switching?.Invoke();
        bool ok = ShowSet(List());
        SwitchDone?.Invoke();
        return ok;
    }

    /// <summary>Turns every other monitor off and shows the desktop on this one only.</summary>
    public static bool Show(Monitor monitor) => ShowSet([monitor]);

    private static bool Showing(List<Monitor> now, IReadOnlyList<Monitor> want) =>
        now.Count(m => m.Active) == want.Count && want.All(w => now.Any(n => n.Active && Same(n, w)));

    /// <summary>
    /// Windows applies a change a moment after saying yes (a screen waking can take seconds): waits until exactly
    /// these screens are on.
    /// </summary>
    private static bool WaitFor(IReadOnlyList<Monitor> want, int ms = 10_000)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            List<Monitor>? now = null;
            try { now = List(); }
            catch (InvalidOperationException) { } // Windows is in the middle of the change: not there yet
            if (now is not null && Showing(now, want)) return true;
            if (clock.ElapsedMilliseconds > ms)
            {
                Log.Warn($"Screen switch: wanted {Describe(want)}, but {(now is null ? "Windows doesn't say what is" : Describe(now.Where(m => m.Active)))} showing after {ms / 1000} s");
                return false;
            }
            Thread.Sleep(200);
        }
    }

    /// <summary>
    /// Waits until every one of these screens has been on for several checks in a row (at least 1.5 s), so none is in
    /// the middle of dropping off DisplayPort when the others go off. Gives up after about 8 s.
    /// </summary>
    private static bool Steady(IReadOnlyList<Monitor> want)
    {
        const int needed = 5, everyMs = 300, giveUpMs = 8_000;
        var clock = Stopwatch.StartNew();
        int inARow = 0;
        while (clock.ElapsedMilliseconds < giveUpMs)
        {
            Thread.Sleep(everyMs);
            bool on;
            try
            {
                var (paths, _) = Query(QDC_ONLY_ACTIVE_PATHS); // the same view KeepOnly works from
                on = want.All(w => paths.Any(p => Drives(p, w)));
            }
            catch (InvalidOperationException) { on = false; }
            inARow = on ? inARow + 1 : 0;
            if (inARow >= needed) return true;
        }
        return false;
    }

    /// <summary>One active path per screen, each on its own source (screens already on keep theirs); null if one can't be driven.</summary>
    private static PathInfo[]? PathsFor(IReadOnlyList<Monitor> want, List<Monitor> connected)
    {
        var (paths, _) = Query(QDC_ALL_PATHS);
        var chosen = new List<PathInfo>();
        foreach (var m in want.OrderByDescending(m => connected.FirstOrDefault(c => Same(c, m))?.Active == true))
        {
            // Only outputs that have a monitor there right now: Windows refuses (or half-applies) a path to an empty one.
            var candidates = paths.Where(p => Drives(p, m) && p.Target.Available != 0 && !chosen.Any(c => Same(c.Source.Adapter, p.Source.Adapter) && c.Source.Id == p.Source.Id)).ToList();
            if (candidates.Count == 0)
            {
                Log.Error($"Screen switch: {m.Name} isn't connected (or no output left to drive it)");
                return null;
            }
            var path = candidates.FirstOrDefault(p => (p.Flags & PATH_ACTIVE) != 0, candidates[0]);
            path.Flags = PATH_ACTIVE;
            path.Source.ModeIdx = INVALID;
            path.Target.ModeIdx = INVALID;
            chosen.Add(path);
        }
        return [.. chosen];
    }

    /// <summary>
    /// Shows exactly these monitors, and waits until Windows does.
    /// Every screen: the setup Windows remembers for all of them (what was set up in Settings), else Extend.
    /// Some of them: once a set was made from the whole layout (see below), Windows remembers it and brings it back
    /// as it was. Otherwise it's made: every screen on, then the others off, which keeps each screen's resolution,
    /// rotation and place (gaps closed), and the main screen when it stays on. Made once per set and layout, so a
    /// setup Windows remembers from before (an upright screen lying flat) doesn't come back.
    /// </summary>
    public static bool ShowSet(IReadOnlyList<Monitor> wanted)
    {
        var connected = List();
        var want = connected.Where(c => wanted.Any(w => Same(w, c))).ToList();
        if (want.Count == 0)
        {
            Log.Info($"Screen switch: none of {Describe(wanted)} is connected, nothing to show");
            return false;
        }
        string names = Describe(want);
        if (Showing(connected, want))
        {
            Log.Info($"Screens: {names} already showing");
            return true;
        }
        bool all = want.Count == connected.Count;
        var supplied = PathsFor(want, connected);
        if (supplied is null) return false;

        if (all || Mem().Made.Contains(SetKey(want)))
        {
            int err = SetDisplayConfig((uint)supplied.Length, supplied, 0, null, SDC_APPLY | SDC_TOPOLOGY_SUPPLIED | SDC_ALLOW_PATH_ORDER_CHANGES);
            if (err == 0 && WaitFor(want))
            {
                Log.Info($"Screens now: {names}");
                if (all) Learn(List());
                return true;
            }
            if (err != 0) Log.Info($"Screen switch: Windows has no setup remembered for {names} ({err})");
        }

        if (all)
        {
            int err = SetDisplayConfig(0, null, 0, null, SDC_APPLY | SDC_TOPOLOGY_EXTEND);
            if (err == 0 && WaitFor(want))
            {
                Log.Info($"Screens now: {names} (extended)");
                Learn(List());
                return true;
            }
            if (err != 0) Log.Warn($"Screen switch: Extend refused ({err})");
        }
        else
        {
            Log.Info($"Screen switch: making {names} from the whole layout (every screen on, then the others off)");
            if (ShowSet(connected))
            {
                // A screen that has just woken can drop off DisplayPort for a moment, and turning the others off
                // then misses it: wait until the wanted screens stay on, and try again a few times if it still fails.
                const int attempts = 3;
                for (int attempt = 1; attempt <= attempts; attempt++)
                {
                    bool steady = Steady(want);
                    int err = steady ? KeepOnly(want) : -1;
                    if (err == 0 && WaitFor(want))
                    {
                        Mem().Made.Add(SetKey(want));
                        SaveMem();
                        Log.Info($"Screens now: {names}");
                        return true;
                    }
                    string why = !steady ? "the screens didn't stay on" : err != 0 ? $"turning the others off failed ({err})" : "Windows didn't show them";
                    if (attempt < attempts) Log.Info($"Screen switch: {why}, trying again ({attempt + 1} of {attempts})");
                    else Log.Warn($"Screen switch: {why}, after {attempts} tries");
                }
            }
        }

        Log.Warn($"Screen switch: letting Windows pick a setup for {names}");
        var present = List();
        var missing = want.Where(w => !present.Any(p => Same(p, w))).ToList();
        if (missing.Count > 0)
        {
            // Handing Windows a screen that isn't there is accepted but changes nothing (or fails with 31).
            Log.Error($"Screen switch to {names} failed: {Describe(missing)} isn't connected right now");
            return false;
        }
        supplied = PathsFor(want, present);
        int last = supplied is null ? -1 : SetDisplayConfig((uint)supplied.Length, supplied, 0, null, SDC_APPLY | SDC_USE_SUPPLIED | SDC_ALLOW_CHANGES | SDC_SAVE);
        bool ok = last == 0 && WaitFor(want);
        if (ok) Log.Info($"Screens now: {names} (as Windows picked)");
        else Log.Error($"Screen switch to {names} failed ({last})");
        return ok;
    }

    /// <summary>Of the screens now on, turns off all but these, keeping their modes; closes the gaps that leaves.</summary>
    private static int KeepOnly(IReadOnlyList<Monitor> want)
    {
        var (paths, modes) = Query(QDC_ONLY_ACTIVE_PATHS);
        var keep = paths.Where(p => want.Any(w => Drives(p, w))).ToArray();
        if (keep.Length != want.Count) return -1;

        var rects = keep.Select(p => SourceRect(p, modes)).ToArray();
        if (rects.Any(r => r is null)) return -2;
        var placed = Compact([.. rects.Select(r => r!.Value)]);

        var kept = new List<ModeInfo>();
        uint Take(uint idx)
        {
            if (idx >= modes.Length) return INVALID;
            kept.Add(modes[idx]);
            return (uint)(kept.Count - 1);
        }
        for (int i = 0; i < keep.Length; i++)
        {
            keep[i].Source.ModeIdx = Take(keep[i].Source.ModeIdx);
            keep[i].Target.ModeIdx = Take(keep[i].Target.ModeIdx);
        }
        var newModes = kept.ToArray();
        for (int i = 0; i < keep.Length; i++) MoveSource(newModes, keep[i].Source.ModeIdx, placed[i].X, placed[i].Y);

        return SetDisplayConfig((uint)keep.Length, keep, (uint)newModes.Length, newModes, SDC_APPLY | SDC_USE_SUPPLIED | SDC_ALLOW_CHANGES | SDC_SAVE);
    }

    /// <summary>
    /// New desktop positions once screens are gone from a side-by-side row: each screen moves left over the gaps, and
    /// the main screen (the one at 0,0) stays the main one; if it's gone, the largest remaining screen becomes it
    /// (the wider one when two are the same size, so not one that's turned upright).
    /// </summary>
    internal static (int X, int Y)[] Compact((int X, int Y, int W, int H)[] rects)
    {
        var pos = rects.Select(r => (r.X, r.Y)).ToArray();
        if (rects.Length == 0) return pos;
        var byX = Enumerable.Range(0, rects.Length).OrderBy(i => rects[i].X).ToArray();
        int right = rects[byX[0]].X + rects[byX[0]].W, shift = 0;
        foreach (int i in byX.Skip(1))
        {
            int x = rects[i].X - shift;
            if (x > right) { shift += x - right; x = right; }
            pos[i] = (x, rects[i].Y);
            right = Math.Max(right, x + rects[i].W);
        }
        int main = Array.FindIndex(rects, r => r.X == 0 && r.Y == 0);
        if (main < 0) main = Enumerable.Range(0, rects.Length).OrderByDescending(i => (long)rects[i].W * rects[i].H).ThenByDescending(i => rects[i].W).First();
        var (dx, dy) = pos[main];
        return pos.Select(p => (p.X - dx, p.Y - dy)).ToArray();
    }
}
