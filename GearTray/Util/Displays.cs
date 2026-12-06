using System.Runtime.InteropServices;

namespace GearTray.Util;

/// <summary>
/// Turns monitors on and off through the Windows display configuration API (what Settings → Display and Win+P use).
/// Switch() shows one connected monitor at a time and moves on to the next one on each call.
/// </summary>
public static unsafe class Displays
{
    public sealed record Monitor(string Name, bool Active, LUID Adapter, uint TargetId, double Hz);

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

    private const uint QDC_ALL_PATHS = 1, PATH_ACTIVE = 1, INVALID = 0xFFFFFFFF;
    private const uint SDC_TOPOLOGY_EXTEND = 0x4, SDC_TOPOLOGY_SUPPLIED = 0x10, SDC_USE_SUPPLIED = 0x20, SDC_APPLY = 0x80, SDC_SAVE = 0x200,
                       SDC_ALLOW_CHANGES = 0x400, SDC_ALLOW_PATH_ORDER_CHANGES = 0x2000;

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PathInfo[] paths, ref uint numModes, [Out] ModeInfo[] modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int SetDisplayConfig(uint numPaths, [In] PathInfo[]? paths, uint numModes, [In] ModeInfo[]? modes, uint flags);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref TargetName info);

    private static PathInfo[] AllPaths()
    {
        for (int attempt = 0; ; attempt++)
        {
            int err = GetDisplayConfigBufferSizes(QDC_ALL_PATHS, out uint np, out uint nm);
            if (err != 0) throw new InvalidOperationException($"GetDisplayConfigBufferSizes failed ({err})");
            var paths = new PathInfo[np];
            var modes = new ModeInfo[nm];
            err = QueryDisplayConfig(QDC_ALL_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero);
            if (err == 0) return paths[..(int)np];
            if (err != 122 /* ERROR_INSUFFICIENT_BUFFER: a monitor came or went */ || attempt > 3)
                throw new InvalidOperationException($"QueryDisplayConfig failed ({err})");
        }
    }

    private static string NameOf(LUID adapter, uint target)
    {
        var n = new TargetName { Type = 2 /* GET_TARGET_NAME */, Size = (uint)Marshal.SizeOf<TargetName>(), Adapter = adapter, Id = target };
        return DisplayConfigGetDeviceInfo(ref n) == 0 && !string.IsNullOrWhiteSpace(n.FriendlyName) ? n.FriendlyName : $"Screen {target}";
    }

    private static bool Same(LUID a, LUID b) => a.Low == b.Low && a.High == b.High;

    /// <summary>Connected monitors in a fixed order (by graphics card output), with whether each is showing the desktop.</summary>
    public static List<Monitor> List()
    {
        var paths = AllPaths();
        var list = new List<Monitor>();
        foreach (var p in paths.Where(p => p.Target.Available != 0))
        {
            if (list.Any(m => Same(m.Adapter, p.Target.Adapter) && m.TargetId == p.Target.Id)) continue;
            var on = paths.FirstOrDefault(q => (q.Flags & PATH_ACTIVE) != 0 && Same(q.Target.Adapter, p.Target.Adapter) && q.Target.Id == p.Target.Id);
            bool active = (on.Flags & PATH_ACTIVE) != 0;
            double hz = active && on.Target.RefreshDen != 0 ? (double)on.Target.RefreshNum / on.Target.RefreshDen : 0;
            list.Add(new Monitor(NameOf(p.Target.Adapter, p.Target.Id), active, p.Target.Adapter, p.Target.Id, hz));
        }
        return list.OrderBy(m => m.Adapter.High).ThenBy(m => m.Adapter.Low).ThenBy(m => m.TargetId).ToList();
    }

    /// <summary>
    /// Raised (on the switching thread) after a switch from the macro: the monitor now showing and the one before.
    /// The tray asks there whether to keep it and goes back by itself if nobody answers (a monitor that's switched
    /// off would otherwise leave every screen dark).
    /// </summary>
    public static event Action<Monitor, Monitor>? Switched;

    /// <summary>Shows only the next connected monitor (after the first one now on). Returns its name, or null if there is nothing to switch to.</summary>
    public static string? Switch()
    {
        var monitors = List();
        if (monitors.Count < 2) return null;
        int current = monitors.FindIndex(m => m.Active);
        var next = monitors[(current + 1) % monitors.Count];
        if (!Show(next)) return null;
        if (current >= 0) Switched?.Invoke(next, monitors[current]);
        return next.Name;
    }

    /// <summary>
    /// Shows the desktop on every connected monitor, side by side, as Win+P → Extend does: with the layout,
    /// resolutions and refresh rates Windows remembers for that. The monitor already on stays on, so no "keep this
    /// screen?" question is needed. Returns false (and logs why) when Windows refused.
    /// </summary>
    public static bool ShowAll()
    {
        if (List().Count(m => !m.Active) == 0)
        {
            Log.Info("Every screen is on already");
            return true;
        }
        int err = SetDisplayConfig(0, null, 0, null, SDC_APPLY | SDC_TOPOLOGY_EXTEND);
        if (err != 0) Log.Error($"Showing every screen failed ({err})");
        else Log.Info("Showing every screen (extended): " + string.Join(", ", List().Where(m => m.Active).Select(m => m.Name)));
        return err == 0;
    }

    /// <summary>Turns every other monitor off and shows the desktop on this one only.</summary>
    public static bool Show(Monitor monitor)
    {
        var paths = AllPaths();
        // the path this monitor had when it was last on, else any path that can drive it
        var candidates = paths.Where(p => Same(p.Target.Adapter, monitor.Adapter) && p.Target.Id == monitor.TargetId).ToList();
        if (candidates.Count == 0) return false;
        var path = candidates.FirstOrDefault(p => (p.Flags & PATH_ACTIVE) != 0, candidates[0]);
        path.Flags = PATH_ACTIVE;
        path.Source.ModeIdx = INVALID;
        path.Target.ModeIdx = INVALID;
        var one = new[] { path };

        // First choice: the resolution and refresh rate Windows remembers for this monitor on its own.
        int err = SetDisplayConfig(1, one, 0, null, SDC_APPLY | SDC_TOPOLOGY_SUPPLIED | SDC_ALLOW_PATH_ORDER_CHANGES);
        if (err != 0)
        {
            Log.Info($"Screen switch: no remembered setup for {monitor.Name} alone ({err}), letting Windows pick the mode");
            err = SetDisplayConfig(1, one, 0, null, SDC_APPLY | SDC_USE_SUPPLIED | SDC_ALLOW_CHANGES | SDC_SAVE);
        }
        if (err != 0) Log.Error($"Screen switch to {monitor.Name} failed ({err})");
        else Log.Info($"Screen switched to {monitor.Name}");
        return err == 0;
    }
}
