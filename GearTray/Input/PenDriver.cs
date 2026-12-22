using System.Runtime.InteropServices;
using GearTray.Devices;

namespace GearTray.Input;

/// <summary>What a pen side button does.</summary>
public enum PenButtonAction { Nothing, LeftClick, RightClick, MiddleClick, Back, Forward }

/// <summary>
/// Where and how the pen moves the cursor. Target is the screen area the whole tablet stands for, VirtualScreen the
/// whole desktop; both in physical pixels (GearTray is per-monitor DPI aware, so Screen and SystemInformation give those).
/// </summary>
public sealed record PenMapping(Rectangle Target, Rectangle VirtualScreen, bool KeepProportions, bool LeftHanded,
    PenButtonAction LowerButton, PenButtonAction UpperButton);

/// <summary>
/// GearTray's basic tablet driver: turns the tablet's pen readings into mouse input with SendInput, the way
/// OpenTabletDriver's absolute mode does. The tablet's area stands for one screen (or all of them): hovering moves the
/// cursor there, the tip is the left button, the side buttons do what's chosen. Apps see a mouse, so there's no pressure
/// or tilt (that would take Windows Ink's pen injection). Runs on the tablet's reading thread.
/// </summary>
public sealed unsafe class PenDriver : IDisposable
{
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT
    {
        [FieldOffset(0)] public int type;          // 0 = mouse
        [FieldOffset(8)] public int dx;
        [FieldOffset(12)] public int dy;
        [FieldOffset(16)] public uint mouseData;   // which X button
        [FieldOffset(20)] public uint dwFlags;
        [FieldOffset(24)] public uint time;
        [FieldOffset(32)] public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT* inputs, int size);
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();

    private const uint MOVE = 0x0001, LEFTDOWN = 0x0002, LEFTUP = 0x0004, RIGHTDOWN = 0x0008, RIGHTUP = 0x0010,
        MIDDLEDOWN = 0x0020, MIDDLEUP = 0x0040, XDOWN = 0x0080, XUP = 0x0100, VIRTUALDESK = 0x4000, ABSOLUTE = 0x8000;

    /// <summary>A second tap this close to the first (tablet units: 1 mm) lands exactly on it, see OnPen.</summary>
    private const int DoubleTapReach = 100;

    private readonly WacomIntuos _tablet;
    private readonly object _gate = new();
    private PenMapping? _mapping;
    // What our input holds down now, by the action it pressed: let go with that same action, even if the choice changed.
    private PenButtonAction _tipHeld, _lowerHeld, _upperHeld;
    private int _lastNx = -1, _lastNy = -1;
    private bool _haveTap;
    private int _tapX, _tapY;
    private long _tapUpAt;
    private bool _penAway = true;                          // out of range: nothing should be held
    private readonly System.Threading.Timer _letGoAgain;   // see ReleaseAll

    public PenDriver(WacomIntuos tablet)
    {
        _tablet = tablet;
        _letGoAgain = new System.Threading.Timer(_ => { lock (_gate) if (_penAway || _mapping is null) ReleaseAll(); });
        tablet.Pen += OnPen;
    }

    /// <summary>Null: the pen doesn't move the cursor (and whatever it held is let go).</summary>
    public PenMapping? Mapping
    {
        get { lock (_gate) return _mapping; }
        set
        {
            lock (_gate)
            {
                _mapping = value;
                if (value is null) ReleaseAll();
                _lastNx = _lastNy = -1;
            }
        }
    }

    private void OnPen(PenSample s)
    {
        lock (_gate)
        {
            var m = _mapping;
            _penAway = !s.InRange;
            if (m is null || !s.InRange)
            {
                ReleaseAll();
                _lastNx = _lastNy = -1;
                return;
            }
            int x = s.X, y = s.Y;
            long now = Environment.TickCount64;
            bool tipDown = s.Tip && _tipHeld == PenButtonAction.Nothing;
            // Windows takes two clicks for a double-click only within a few pixels of each other, and a hand moves
            // further than that between two taps of a pen. A tap that comes within the double-click time and 1 mm of
            // the last one lands exactly where that one did.
            if (tipDown && _haveTap && now - _tapUpAt <= GetDoubleClickTime()
                && Math.Abs(x - _tapX) <= DoubleTapReach && Math.Abs(y - _tapY) <= DoubleTapReach)
            {
                x = _tapX;
                y = _tapY;
            }

            var (px, py) = ToScreen(m, _tablet.MaxX, _tablet.MaxY, x, y);
            int nx = Normalize(px, m.VirtualScreen.Left, m.VirtualScreen.Width);
            int ny = Normalize(py, m.VirtualScreen.Top, m.VirtualScreen.Height);
            var inputs = stackalloc INPUT[4];
            int n = 0;
            if (nx != _lastNx || ny != _lastNy)
            {
                inputs[n++] = new INPUT { dx = nx, dy = ny, dwFlags = MOVE | ABSOLUTE | VIRTUALDESK };
                _lastNx = nx;
                _lastNy = ny;
            }
            var held = (_tipHeld, _lowerHeld, _upperHeld);
            bool tipWasHeld = _tipHeld != PenButtonAction.Nothing;
            Button(ref _tipHeld, s.Tip, PenButtonAction.LeftClick, inputs, ref n);
            Button(ref _lowerHeld, s.LowerButton, m.LowerButton, inputs, ref n);
            Button(ref _upperHeld, s.UpperButton, m.UpperButton, inputs, ref n);
            if (tipDown) { _tapX = x; _tapY = y; }
            if (tipWasHeld && _tipHeld == PenButtonAction.Nothing) { _tapUpAt = now; _haveTap = true; }
            if (n > 0 && Send(inputs, n) == 0) (_tipHeld, _lowerHeld, _upperHeld) = held; // the next report tries again
        }
    }

    private static int _refusedLogged;

    /// <summary>Hands the input to Windows; says so in the log, once, if Windows doesn't take it.</summary>
    private static uint Send(INPUT* inputs, int n)
    {
        uint taken = SendInput((uint)n, inputs, sizeof(INPUT));
        if (taken != n && Interlocked.Exchange(ref _refusedLogged, 1) == 0)
            Util.Log.Warn($"Tablet: Windows took {taken} of {n} pen inputs (error {Marshal.GetLastWin32Error()}). " +
                          "An app running as administrator in front refuses input from one that isn't.");
        return taken;
    }

    /// <summary>Diagnostics: the cursor moved to a pixel the way the pen moves it. Whether Windows took the move.</summary>
    public static bool MoveCursor(int x, int y, Rectangle desktop)
    {
        var input = new INPUT
        {
            dx = Normalize(x, desktop.Left, desktop.Width),
            dy = Normalize(y, desktop.Top, desktop.Height),
            dwFlags = MOVE | ABSOLUTE | VIRTUALDESK,
        };
        return Send(&input, 1) == 1;
    }

    /// <summary>Lets go of every button the pen holds down (out of range, unplugged, switched off).</summary>
    private void ReleaseAll()
    {
        var inputs = stackalloc INPUT[3];
        int n = 0;
        var held = (_tipHeld, _lowerHeld, _upperHeld);
        Button(ref _tipHeld, false, PenButtonAction.Nothing, inputs, ref n);
        Button(ref _lowerHeld, false, PenButtonAction.Nothing, inputs, ref n);
        Button(ref _upperHeld, false, PenButtonAction.Nothing, inputs, ref n);
        if (n == 0 || Send(inputs, n) != 0) return;
        // Refused: a UAC prompt or the lock screen came up while the pen was down, and Windows takes no input meanwhile.
        // The button is still held for the programs, so it's let go of again until Windows takes it.
        (_tipHeld, _lowerHeld, _upperHeld) = held;
        try { _letGoAgain.Change(500, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    private static void Button(ref PenButtonAction held, bool down, PenButtonAction action, INPUT* inputs, ref int n)
    {
        if (down && held == PenButtonAction.Nothing && action != PenButtonAction.Nothing)
        {
            inputs[n++] = Click(action, down: true);
            held = action;
        }
        else if (!down && held != PenButtonAction.Nothing)
        {
            inputs[n++] = Click(held, down: false);
            held = PenButtonAction.Nothing;
        }
    }

    private static INPUT Click(PenButtonAction action, bool down) => action switch
    {
        PenButtonAction.LeftClick => new INPUT { dwFlags = down ? LEFTDOWN : LEFTUP },
        PenButtonAction.RightClick => new INPUT { dwFlags = down ? RIGHTDOWN : RIGHTUP },
        PenButtonAction.MiddleClick => new INPUT { dwFlags = down ? MIDDLEDOWN : MIDDLEUP },
        PenButtonAction.Back => new INPUT { dwFlags = down ? XDOWN : XUP, mouseData = 1 },
        PenButtonAction.Forward => new INPUT { dwFlags = down ? XDOWN : XUP, mouseData = 2 },
        _ => default,
    };

    /// <summary>
    /// A point on the tablet (tablet units) as a pixel in the mapping's target. With KeepProportions only the middle part
    /// of the tablet with the target's shape is used (a band at two edges is left out), so a circle drawn stays round.
    /// </summary>
    public static (int X, int Y) ToScreen(PenMapping m, int maxX, int maxY, int x, int y)
    {
        if (m.LeftHanded) { x = maxX - x; y = maxY - y; }
        double ax = 0, ay = 0, aw = Math.Max(1, maxX), ah = Math.Max(1, maxY);
        var t = m.Target;
        if (m.KeepProportions && t.Width > 0 && t.Height > 0)
        {
            double screen = (double)t.Width / t.Height, tablet = aw / ah;
            if (screen > tablet) { double h = aw / screen; ay = (ah - h) / 2; ah = h; }
            else { double w = ah * screen; ax = (aw - w) / 2; aw = w; }
        }
        double fx = Math.Clamp((x - ax) / aw, 0, 1), fy = Math.Clamp((y - ay) / ah, 0, 1);
        int px = t.Left + (int)Math.Min(t.Width - 1, fx * t.Width);
        int py = t.Top + (int)Math.Min(t.Height - 1, fy * t.Height);
        return (px, py);
    }

    /// <summary>
    /// A pixel as SendInput's absolute coordinate (0–65535 across the whole desktop). Windows rounds these down to a
    /// pixel, so this rounds up to land on the pixel meant.
    /// </summary>
    public static int Normalize(int pixel, int origin, int size) =>
        size <= 0 ? 0 : (int)Math.Clamp(((long)(pixel - origin) * 65536 + size - 1) / size, 0, 65535);

    public void Dispose()
    {
        _tablet.Pen -= OnPen;
        Mapping = null;
        _letGoAgain.Dispose();
    }
}
