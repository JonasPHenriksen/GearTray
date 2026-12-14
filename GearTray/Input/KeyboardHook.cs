using System.Runtime.InteropServices;
using System.Text;
using GearTray.Util;

namespace GearTray.Input;

/// <summary>From = virtual-key code pressed; To = virtual-key code sent instead, or 0 to disable the key.</summary>
public sealed record KeyRemap(int From, int To)
{
    public override string ToString() => $"{KeyNames.Name(From)}  →  {(To == 0 ? "disabled" : KeyNames.Name(To))}";
}

/// <summary>
/// Low-level keyboard hook on its own thread: starts macros, blocks shortcuts (see ShortcutBlocker), applies remaps
/// and records new macros. Keys GearTray sends itself are marked and passed through. Only installed while needed.
/// Works for every keyboard, not just the Razer.
/// </summary>
public sealed unsafe class KeyboardHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13, WM_KEYUP = 0x101, WM_SYSKEYUP = 0x105, WM_QUIT = 0x12;
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12;
    private const uint LLKHF_LOWER_IL_INJECTED = 0x02;

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int id, HookProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessageW(byte* msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint threadId, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, char* name, int max);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(int exStyle, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(byte* msg);
    [DllImport("user32.dll")] private static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE* devices, uint count, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }
    private const uint WM_INPUT = 0x00FF, WM_TIMER = 0x0113, RIDEV_INPUTSINK = 0x100;
    private const uint WM_SIMULATE_DROP = 0x8000 + 0x50; // --kb-hook-test: unhook as Windows would, without telling the thread
    private static readonly IntPtr HWND_MESSAGE = new(-3);
    private int _hookCalls, _reinstalls, _hookErrors;
    private long _slowestTicks;
    private long _lastErrorLog = long.MinValue / 2; // Environment.TickCount64 of the last hook error logged (hook thread only)

    /// <summary>How often the hook was called (diagnostics).</summary>
    public int HookCalls => Volatile.Read(ref _hookCalls);
    /// <summary>How often the watchdog found the hook removed and put it back (diagnostics).</summary>
    public int Reinstalls => Volatile.Read(ref _reinstalls);
    /// <summary>How often the hook callback failed and the key was passed on as it was (diagnostics).</summary>
    public int HookErrors => Volatile.Read(ref _hookErrors);
    /// <summary>The slowest answer the hook gave Windows so far, in milliseconds (diagnostics).</summary>
    public double SlowestMs => Volatile.Read(ref _slowestTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Diagnostics: remove the hook behind the watchdog's back, the way Windows does after a timeout.</summary>
    public void SimulateDrop() => PostThreadMessageW(_threadId, WM_SIMULATE_DROP, IntPtr.Zero, IntPtr.Zero);

    // Watchdog. Windows silently removes a low-level hook that once answered too slowly (LowLevelHooksTimeout, e.g.
    // while a game loads and the PC is swamped), and never says so. Raw keyboard input still arrives then, so the hook
    // thread also listens to that: several real key events with no call of the hook means it's gone, and it's put back.
    private long _lastHookCall;     // Environment.TickCount64 of the last real (not injected) key event the hook saw
    private int _rawSinceHook;      // raw key events since then

    private readonly HookProc _proc;            // kept alive for as long as the hook exists
    private Thread? _thread;
    private uint _threadId;
    private volatile ShortcutBlocker? _shortcuts;   // the Shortcuts list; its state belongs to the hook thread
    private volatile Dictionary<int, int> _remaps = [];
    private volatile Macro[] _macros = [];
    private readonly HashSet<int> _swallowUp = [];
    private readonly ScreenChord _chord = new();
    private readonly System.Threading.Timer _chordTimer;
    private volatile Action<int, bool>? _recorder;

    /// <summary>
    /// Raised on the hook thread for every real key event while WantKeyEvents is set (the ripple effect):
    /// virtual key, scan code, extended flag, released.
    /// </summary>
    public event Action<int, int, bool, bool>? KeyEvent;
    private volatile bool _wantKeyEvents;

    public KeyboardHook()
    {
        _proc = Proc;
        // a pause after the screen keys: show what was pressed (a later key-up starts the wait again)
        _chordTimer = new System.Threading.Timer(_ =>
        {
            if (_chord.Due(Environment.TickCount64) is { } screens) MacroPlayer.ShowScreens(screens);
        });
    }

    /// <summary>shortcuts: what to block now (null: nothing).</summary>
    internal void Configure(ShortcutRules? shortcuts, IEnumerable<KeyRemap> remaps, IEnumerable<Macro> macros)
    {
        if (shortcuts is null) _shortcuts = null;
        else if (_shortcuts is { } blocker) blocker.Rules = shortcuts;
        else _shortcuts = new ShortcutBlocker(shortcuts) { WinKeysDown = WinKeysDown };
        _remaps = remaps.Where(r => r.From != 0).GroupBy(r => r.From).ToDictionary(g => g.Key, g => g.Last().To);
        _macros = macros.Where(m => m.Enabled && m.TriggerVk != 0 && m.HasAction).ToArray();
        UpdateRunning();
    }

    /// <summary>Key events for effects (e.g. ripple). Keeps the hook installed while true.</summary>
    public bool WantKeyEvents { get => _wantKeyEvents; set { _wantKeyEvents = value; UpdateRunning(); } }

    /// <summary>While recording, every key goes to the recorder and nowhere else. Stop with StopRecording.</summary>
    public void StartRecording(Action<int, bool> recorder)
    {
        _recorder = recorder;
        UpdateRunning();
    }

    public void StopRecording()
    {
        _recorder = null;
        UpdateRunning();
    }

    private void UpdateRunning()
    {
        bool needed = _shortcuts is not null || _remaps.Count > 0 || _macros.Length > 0 || _recorder is not null || _wantKeyEvents;
        if (needed && _thread is null) Start();
        else if (!needed && _thread is not null) Stop();
    }

    private void Start()
    {
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            IntPtr hook = Install(first: true);
            // Raw keyboard input for the watchdog, to an invisible message-only window of this thread.
            IntPtr sink = CreateWindowExW(0, "STATIC", "GearTray keyboard watchdog", 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (sink != IntPtr.Zero)
            {
                var rid = new RAWINPUTDEVICE { UsagePage = 0x01, Usage = 0x06 /* keyboard */, Flags = RIDEV_INPUTSINK, Target = sink };
                if (!RegisterRawInputDevices(&rid, 1, (uint)sizeof(RAWINPUTDEVICE))) Log.Warn("Keyboard hook watchdog: raw input unavailable");
            }
            SetTimer(IntPtr.Zero, UIntPtr.Zero, 5000, IntPtr.Zero); // retries a hook that couldn't be installed
            _lastHookCall = Environment.TickCount64;
            _rawSinceHook = 0;
            ready.Set();
            byte* msg = stackalloc byte[48];
            bool simulated = false; // the hook was last removed by --kb-hook-test, not found gone
            while (GetMessageW(msg, IntPtr.Zero, 0, 0) > 0)
            {
                uint id = *(uint*)(msg + 8); // MSG.message (after the 8-byte hwnd)
                if (id == WM_INPUT)
                {
                    // Key events reach the hook before raw input, so 4 raw events and 2 s with no hook call: it's gone.
                    if (hook != IntPtr.Zero && ++_rawSinceHook >= 4 && Environment.TickCount64 - Volatile.Read(ref _lastHookCall) > 2000)
                    {
                        UnhookWindowsHookEx(hook); // fails harmlessly when Windows already removed it
                        hook = Install(first: false);
                        Interlocked.Increment(ref _reinstalls);
                        // What's known: keys came in and the hook wasn't called. Windows may have removed it (a slow
                        // answer), or another program's hook kept the keys from it; only the test's removal is certain.
                        string why = simulated ? "the test had removed it" : "it had stopped being called";
                        simulated = false;
                        string slowest = FormattableString.Invariant($"slowest answer so far {SlowestMs:0.#} ms");
                        LogLater(hook != IntPtr.Zero
                            ? $"Keyboard hook: {why} ({slowest}); installed it again"
                            : $"Keyboard hook: {why} ({slowest}), and installing it again failed; trying every 5 s", warn: true);
                    }
                }
                else if (id == WM_SIMULATE_DROP)
                {
                    UnhookWindowsHookEx(hook); // `hook` keeps the dead handle, as after a real removal
                    simulated = true;
                    LogLater("Keyboard hook: removed for the test");
                }
                else if (id == WM_TIMER && hook == IntPtr.Zero)
                {
                    hook = Install(first: false);
                    if (hook != IntPtr.Zero) LogLater("Keyboard hook installed");
                }
                DispatchMessageW(msg); // WM_INPUT needs DefWindowProc to clean up
            }
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            if (sink != IntPtr.Zero) DestroyWindow(sink); // its raw input registration goes with it
        }) { IsBackground = true, Name = "GearTray keyboard hook", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        ready.Wait(2000);
        Log.Info("Keyboard hook on");
    }

    /// <summary>Installs the hook (on the hook thread). Zero when it failed; the thread's timer tries again.</summary>
    private IntPtr Install(bool first)
    {
        IntPtr hook = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, GetModuleHandleW(null), 0);
        if (hook == IntPtr.Zero && first) LogLater($"Keyboard hook failed (error {Marshal.GetLastWin32Error()}); trying again every 5 s", error: true);
        Volatile.Write(ref _lastHookCall, Environment.TickCount64);
        _rawSinceHook = 0;
        if (!first)
        {
            // Put back after a gap: key releases may have been missed meanwhile (on this thread, like the hook itself).
            _shortcuts?.Reset();
            _swallowUp.Clear();
        }
        return hook;
    }

    /// <summary>
    /// Writes a log line from the thread pool: this thread answers every key event, and a slow write here (right after
    /// putting the hook back, say) could make the hook miss Windows' deadline.
    /// </summary>
    private static void LogLater(string line, bool warn = false, bool error = false) =>
        ThreadPool.QueueUserWorkItem(_ => { if (error) Log.Error(line); else if (warn) Log.Warn(line); else Log.Info(line); });

    private void Stop()
    {
        if (_thread is null) return;
        for (int i = 0; i < 20 && !PostThreadMessageW(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero); i++) Thread.Sleep(10);
        _thread.Join(2000);
        _thread = null;
        Log.Info("Keyboard hook off");
    }

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
    /// <summary>Alt, Ctrl and Shift held, as Hotkey's flags.</summary>
    private static int Modifiers() =>
        (Down(VK_MENU) ? Hotkey.Alt : 0) | (Down(VK_CONTROL) ? Hotkey.Ctrl : 0) | (Down(VK_SHIFT) ? Hotkey.Shift : 0);
    /// <summary>The Windows keys really down, as ShortcutBlocker.WinKeysDown wants them (bit 1: left, bit 2: right).</summary>
    private static int WinKeysDown() =>
        (Down(ShortcutBlocker.VK_LWIN) ? 1 : 0) | (Down(ShortcutBlocker.VK_RWIN) ? 2 : 0);

    /// <summary>The desktop, a taskbar or a File Explorer window is in front (by window class: cheap, no process lookup).</summary>
    private static bool ExplorerInFront()
    {
        IntPtr w = GetForegroundWindow();
        if (w == IntPtr.Zero) return false;
        char* name = stackalloc char[32];
        int n = GetClassNameW(w, name, 32);
        return new ReadOnlySpan<char>(name, n) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "CabinetWClass" or "ExploreWClass";
    }

    private IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { return Answer(code, wParam, lParam); }
        catch (Exception ex)
        {
            // An exception leaving a hook callback ends the whole process: pass the key on and note it (once a minute
            // at most, from the thread pool, so a key repeating into the same fault doesn't flood the log).
            int errors = Interlocked.Increment(ref _hookErrors);
            long now = Environment.TickCount64;
            if (now - _lastErrorLog >= 60_000)
            {
                _lastErrorLog = now;
                LogLater($"Keyboard hook: error #{errors} ({ex.GetType().Name}: {ex.Message}); the key was passed on", error: true);
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }
        finally
        {
            long took = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            if (took > Volatile.Read(ref _slowestTicks)) Volatile.Write(ref _slowestTicks, took); // only this thread writes it
        }
    }

    private IntPtr Answer(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var k = (KBDLLHOOKSTRUCT*)lParam;
            Volatile.Write(ref _lastHookCall, Environment.TickCount64); // alive (typed or sent keys alike: both make raw input)
            _rawSinceHook = 0;
            Interlocked.Increment(ref _hookCalls);
            if (k->dwExtraInfo != MacroPlayer.Marker)
            {
                int vk = (int)k->vkCode;
                bool up = wParam == WM_KEYUP || wParam == WM_SYSKEYUP;
                // Sent by a program without admin rights. GearTray runs elevated, so whatever it sends in answer reaches
                // elevated windows too, which that program can't type into: it must not lend its rights. So no recording
                // (a macro is played later with GearTray's rights), no key or text macros and no remaps for these. Screen
                // keys and the shortcut blocker still apply: neither sends keys on the sender's behalf, and remote-desktop
                // tools (Parsec) send the remote keyboard this way.
                bool lowerIL = (k->flags & LLKHF_LOWER_IL_INJECTED) != 0;

                if (_recorder is { } rec)
                {
                    if (lowerIL) return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                    rec(vk, up);
                    return 1;
                }
                if (_wantKeyEvents) KeyEvent?.Invoke(vk, (int)k->scanCode, (k->flags & 0x01) != 0, up);

                // Macros come first: the user's own key wins over a shortcut on the same key.
                if (up && _swallowUp.Remove(vk))
                {
                    // release of a macro trigger; the last screen key let go shows the screens held together
                    if (_chord.Up(vk, Environment.TickCount64)) _chordTimer.Change(ScreenChord.Wait + 20, Timeout.Infinite);
                    return 1;
                }
                if (!up)
                {
                    foreach (var m in _macros)
                    {
                        if (m.TriggerVk != vk || m.Ctrl != Down(VK_CONTROL) || m.Shift != Down(VK_SHIFT) || m.Alt != Down(VK_MENU)) continue;
                        if (m.Screen > 0)
                        {
                            _swallowUp.Add(vk);
                            _chord.Down(vk, m.Screen, Environment.TickCount64);
                            return 1;
                        }
                        if (lowerIL && !m.IsScreenAction) continue; // keys or text: not on its behalf (see above)
                        if (m.IsScreenAction && _swallowUp.Contains(vk)) return 1; // held down: switch once, not on every repeat
                        _swallowUp.Add(vk);
                        MacroPlayer.Play(m);
                        return 1;
                    }
                }

                // A remapped key is the remap's business, not a shortcut (a Windows key remapped to something else);
                // a key the remap leaves alone (sent without admin rights) is the blocker's again.
                if (_shortcuts is { } sb && (lowerIL || !_remaps.ContainsKey(vk)) && sb.Block(vk, up, Modifiers, ExplorerInFront, out var inject))
                {
                    if (inject != ShortcutBlocker.Inject.None)
                    {
                        MacroPlayer.Key(ShortcutBlocker.MaskKey, false);
                        MacroPlayer.Key(ShortcutBlocker.MaskKey, true);
                    }
                    if (inject == ShortcutBlocker.Inject.MaskThenRelease) MacroPlayer.Key(vk, up: true); // marked: passes this hook
                    return 1;
                }

                if (!lowerIL && _remaps.TryGetValue(vk, out int to))
                {
                    if (to != 0) MacroPlayer.Key(to, up);
                    return 1;
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    public void Dispose()
    {
        _chordTimer.Dispose();
        Stop();
    }
}

public static class KeyNames
{
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint mapType);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetKeyNameTextW(int lParam, StringBuilder name, int size);

    /// <summary>Readable key name as Windows shows it ("Caps Lock", "Right Ctrl").</summary>
    public static string Name(int vk)
    {
        if (vk == 0x13) return "Pause"; // its scan code is E1 1D 45, which would read as "Ctrl"
        uint scan = MapVirtualKeyW((uint)vk, 4 /* VK_TO_VSC_EX */);
        if (scan != 0)
        {
            int lParam = (int)((scan & 0xFF) << 16) | ((scan & 0xFF00) == 0xE000 ? 1 << 24 : 0);
            var sb = new StringBuilder(64);
            if (GetKeyNameTextW(lParam, sb, sb.Capacity) > 0) return sb.ToString();
        }
        return ((Keys)vk).ToString();
    }
}
