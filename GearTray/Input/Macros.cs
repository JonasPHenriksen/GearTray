using System.Runtime.InteropServices;

namespace GearTray.Input;

public sealed record MacroStep([property: Util.Between(0, 255)] int Vk, bool Up, [property: Util.Between(0, 10_000)] int DelayMs);

/// <summary>
/// A key (optionally with Ctrl/Shift/Alt) that plays recorded key presses with their timing, or types a text.
/// Runs in software, so it works with any keyboard while GearTray is running.
/// </summary>
public sealed class Macro
{
    public string Name { get; set; } = "Macro";
    public bool Enabled { get; set; } = true;
    [Util.Between(0, 255)] public int TriggerVk { get; set; }
    public bool Ctrl { get; set; }
    public bool Shift { get; set; }
    public bool Alt { get; set; }
    /// <summary>Recorded key presses (used when Text is empty).</summary>
    public List<MacroStep> Steps { get; set; } = [];
    /// <summary>Text to type instead of key presses.</summary>
    public string? Text { get; set; }
    /// <summary>Play the recorded delays (false = as fast as possible, 10 ms apart).</summary>
    public bool KeepTiming { get; set; } = true;
    /// <summary>Instead of keys or text: show only the next connected monitor (AOC only ↔ MSI only).</summary>
    public bool SwitchScreen { get; set; }
    /// <summary>Instead of keys or text: show every connected monitor, extended (Win+P → Extend).</summary>
    public bool BothScreens { get; set; }
    /// <summary>
    /// Instead of keys or text: a screen key (1 = the leftmost screen). Shows that screen only; screen keys held
    /// together show those screens together, once the last one is let go.
    /// </summary>
    [Util.Between(0, 6)] public int Screen { get; set; }

    /// <summary>A copy to change without changing this one (which may be in use).</summary>
    public Macro Clone() => (Macro)MemberwiseClone();

    /// <summary>A screen action: runs once per press, not again for every auto-repeat while the key is held.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsScreenAction => SwitchScreen || BothScreens || Screen > 0;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasAction => IsScreenAction || Steps.Count > 0 || !string.IsNullOrEmpty(Text);

    [System.Text.Json.Serialization.JsonIgnore]
    public string TriggerName =>
        (Ctrl ? "Ctrl+" : "") + (Shift ? "Shift+" : "") + (Alt ? "Alt+" : "") + (TriggerVk == 0 ? "?" : KeyNames.Name(TriggerVk));

    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary => Screen > 0 ? $"screen {Screen} (hold with other screen keys to combine)"
        : SwitchScreen ? "switches to the other screen"
        : BothScreens ? "shows both screens"
        : !string.IsNullOrEmpty(Text)
        ? $"types “{(Text.Length > 30 ? Text[..30] + "…" : Text)}”"
        : $"{Steps.Count(s => !s.Up)} key presses";

    public override string ToString() => $"{(Enabled ? "" : "(off) ")}{TriggerName}  →  {Name}: {Summary}";

    // ---------- the Screen keys block: one key per screen, kept as macros ----------

    /// <summary>The macro the Screen keys block shows for this screen: the first one that's on, or null.</summary>
    public static Macro? KeyOfScreen(IEnumerable<Macro> macros, int screen) => macros.FirstOrDefault(m => m.Screen == screen && m.Enabled);

    /// <summary>
    /// The screen keys as set in their block, then the other macros. An unchanged key stays as it was saved, another key
    /// keeps its Ctrl, Shift and Alt, and no key takes it away.
    /// </summary>
    /// <param name="keys">Screen 1, 2, 3…: the macro it had, if any, and the key it has now (0 = none).</param>
    public static List<Macro> WithScreenKeys(IReadOnlyList<(Macro? Saved, int Vk)> keys, IEnumerable<Macro> others)
    {
        var list = new List<Macro>();
        for (int i = 0; i < keys.Count; i++)
        {
            var (saved, vk) = keys[i];
            if (vk == 0) continue;
            if (saved?.TriggerVk == vk) { list.Add(saved); continue; }
            var m = saved?.Clone() ?? new Macro { Name = $"Screen {i + 1}", Screen = i + 1 };
            m.TriggerVk = vk;
            list.Add(m);
        }
        list.AddRange(others);
        return list;
    }

    /// <summary>Two macros that are on and start with the same keys, one of them a screen key: only one of them would work.</summary>
    public static (Macro First, Macro Second)? Clash(IReadOnlyList<Macro> macros)
    {
        var on = macros.Where(m => m.Enabled && m.TriggerVk != 0 && m.HasAction).ToList();
        foreach (var a in on.Where(m => m.Screen > 0))
            if (on.FirstOrDefault(b => b != a && b.TriggerName == a.TriggerName) is { } b) return (a, b);
        return null;
    }
}

/// <summary>
/// Collects the screen keys pressed for one switch: held together or tapped one after another. Once no screen key
/// is held and none was pressed for Wait ms, the screens collected are the set to show (Due). A key whose release
/// never arrived (hook removed meanwhile) is dropped after 2 s without a key-down: a held key repeats much faster.
/// Called from the hook thread and a timer, hence the lock.
/// </summary>
internal sealed class ScreenChord
{
    public const int Wait = 1000;
    private readonly Lock _lock = new();
    private readonly Dictionary<int, long> _down = []; // vk → time of its last key-down (auto-repeat included)
    private readonly SortedSet<int> _screens = [];
    private long _released = long.MinValue / 2;          // when the last screen key was let go

    public void Down(int vk, int screen, long now)
    {
        lock (_lock)
        {
            foreach (var stale in _down.Where(d => now - d.Value > 2000).Select(d => d.Key).ToList()) _down.Remove(stale);
            if (_down.Count == 0 && now - _released >= Wait) _screens.Clear(); // a new switch
            _down[vk] = now;
            _screens.Add(screen);
        }
    }

    /// <summary>True when this was the last screen key held: check Due once Wait ms have passed.</summary>
    public bool Up(int vk, long now)
    {
        lock (_lock)
        {
            if (!_down.Remove(vk) || _down.Count > 0) return false;
            _released = now;
            return _screens.Count > 0;
        }
    }

    /// <summary>The screens to show once nothing was pressed for Wait ms after the last release, else null.</summary>
    public int[]? Due(long now)
    {
        lock (_lock)
        {
            if (_down.Count > 0 || _screens.Count == 0 || now - _released < Wait) return null;
            var screens = _screens.ToArray();
            _screens.Clear();
            return screens;
        }
    }
}

/// <summary>Plays macros with SendInput on a background thread. Keys we send are marked so the hook ignores them.</summary>
public static unsafe class MacroPlayer
{
    public static readonly IntPtr Marker = 0x4754_4B42; // "GTKB", shared with KeyboardHook

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT
    {
        [FieldOffset(0)] public int type;
        [FieldOffset(8)] public ushort wVk;
        [FieldOffset(10)] public ushort wScan;
        [FieldOffset(12)] public uint dwFlags;
        [FieldOffset(16)] public uint time;
        [FieldOffset(24)] public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT* inputs, int size);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint mapType);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    private static int _playing;    // a key or text macro is playing
    private static int _switching;  // a screen switch is running (its own flag: a macro and a switch don't hold each other up)

    private static int[]? _nextScreens;

    /// <summary>
    /// Shows exactly these screens (the screen keys pressed). Pressed again while a switch is still going (screens
    /// can take seconds to wake): the newest choice runs right after it, so the last keys pressed always win.
    /// </summary>
    public static void ShowScreens(int[] screens)
    {
        Volatile.Write(ref _nextScreens, screens);
        if (Interlocked.Exchange(ref _switching, 1) == 1) return; // the running switch picks it up
        new Thread(() =>
        {
            try
            {
                while (Interlocked.Exchange(ref _nextScreens, null) is { } next)
                {
                    try { GearTray.Util.Displays.ShowNumbers(next); }
                    catch (Exception ex) { GearTray.Util.Log.Error($"Screen switch failed: {ex.Message}"); }
                }
            }
            finally
            {
                Volatile.Write(ref _switching, 0);
                if (Volatile.Read(ref _nextScreens) is { } late) ShowScreens(late); // pressed just as it finished
            }
        }) { IsBackground = true, Name = "GearTray screen switch" }.Start();
    }

    /// <summary>
    /// Switches back ("Keep this screen?" got no answer), one after the other with the screen keys' own switches. Not when
    /// a screen key is pressed meanwhile: the last keys pressed win.
    /// </summary>
    public static void SwitchBack(Action switchBack)
    {
        new Thread(() =>
        {
            for (int i = 0; Interlocked.Exchange(ref _switching, 1) == 1; i++)
            {
                if (i >= 600) return; // a minute: whatever is going on, it's no longer this switch
                Thread.Sleep(100);
            }
            try { if (Volatile.Read(ref _nextScreens) is null) switchBack(); }
            catch (Exception ex) { GearTray.Util.Log.Error("Switching the screen back failed", ex); }
            finally
            {
                Volatile.Write(ref _switching, 0);
                if (Volatile.Read(ref _nextScreens) is { } late) ShowScreens(late);
            }
        }) { IsBackground = true, Name = "GearTray screen switch back" }.Start();
    }

    /// <summary>Starts playing unless a macro is already playing.</summary>
    public static void Play(Macro m)
    {
        if (m.IsScreenAction)
        {
            if (Interlocked.Exchange(ref _switching, 1) == 1) return;
            // off the hook thread: a display change takes a second or two, far longer than a hook may block
            bool both = m.BothScreens;
            new Thread(() =>
            {
                try { if (both) GearTray.Util.Displays.ShowAll(); else GearTray.Util.Displays.Switch(); }
                catch (Exception ex) { GearTray.Util.Log.Error($"Screen switch failed: {ex.Message}"); }
                finally
                {
                    Volatile.Write(ref _switching, 0);
                    if (Volatile.Read(ref _nextScreens) is { } late) ShowScreens(late); // screen keys pressed meanwhile
                }
            }) { IsBackground = true, Name = "GearTray screen switch" }.Start();
            return;
        }
        if (Interlocked.Exchange(ref _playing, 1) == 1) return;
        var steps = m.Steps.ToList();
        string? text = m.Text;
        bool timing = m.KeepTiming;
        bool ctrl = m.Ctrl, shift = m.Shift, alt = m.Alt;
        new Thread(() =>
        {
            try
            {
                long start = Environment.TickCount64;
                Thread.Sleep(30); // let the trigger key's own release go through first
                // The trigger's Ctrl/Shift/Alt would still be held for the first keys (Ctrl+F5 playing "a" gives
                // Ctrl+A): wait until they're let go, but not forever (someone holding them on purpose).
                while (Environment.TickCount64 - start < 500
                       && ((ctrl && Down(0x11)) || (shift && Down(0x10)) || (alt && Down(0x12)))) Thread.Sleep(5);
                if (!string.IsNullOrEmpty(text)) TypeText(text);
                else
                    foreach (var s in steps)
                    {
                        Thread.Sleep(timing ? Math.Clamp(s.DelayMs, 0, 10_000) : 10);
                        Key(s.Vk, s.Up);
                    }
            }
            finally
            {
                // A recording can end with a key still down (stopped before it was let go): never leave it held.
                foreach (int vk in LeftDown(steps)) Key(vk, up: true);
                Volatile.Write(ref _playing, 0);
            }
        }) { IsBackground = true, Name = "GearTray macro" }.Start();
    }

    /// <summary>
    /// Press or release a key as its scan code (what games read), like AutoHotkey. marked: GearTray's own hook lets it
    /// through untouched (unmarked only for tests that need the hook to judge the key as if it were typed).
    /// </summary>
    public static void Key(int vk, bool up, bool marked = true)
    {
        uint scan = MapVirtualKeyW((uint)vk, 4 /* MAPVK_VK_TO_VSC_EX */);
        var input = new INPUT
        {
            type = 1,
            wScan = (ushort)(scan & 0xFF),
            dwFlags = 0x8 /* SCANCODE */ | (up ? 0x2u : 0) | ((scan & 0xFF00) == 0xE000 ? 0x1u : 0),
            dwExtraInfo = marked ? Marker : IntPtr.Zero,
        };
        // Keys without a scan code (media keys), and Pause: its scan code is E1 1D (45), and 1D alone is Left Ctrl.
        if (scan == 0 || (scan & 0xFF00) == 0xE100) { input.wVk = (ushort)vk; input.wScan = 0; input.dwFlags &= ~0x9u; }
        SendInput(1, &input, sizeof(INPUT));
    }

    /// <summary>The keys these steps press and don't let go again, the last pressed first.</summary>
    internal static List<int> LeftDown(IEnumerable<MacroStep> steps)
    {
        var down = new List<int>();
        foreach (var s in steps) { down.Remove(s.Vk); if (!s.Up) down.Insert(0, s.Vk); }
        return down;
    }

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static void TypeText(string text)
    {
        foreach (char ch in text.Replace("\r\n", "\n"))
        {
            if (ch == '\n') { Key(0x0D, false); Key(0x0D, true); continue; }
            var down = new INPUT { type = 1, wScan = ch, dwFlags = 0x4 /* UNICODE */, dwExtraInfo = Marker };
            var up = down with { };
            up.dwFlags |= 0x2;
            SendInput(1, &down, sizeof(INPUT));
            SendInput(1, &up, sizeof(INPUT));
            Thread.Sleep(5);
        }
    }
}
