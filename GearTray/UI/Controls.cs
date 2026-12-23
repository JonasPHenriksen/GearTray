using GearTray.Util;

namespace GearTray.UI;

/// <summary>Combo box entry with a display text and a typed value.</summary>
internal sealed record Item<T>(string Text, T Value)
{
    public override string ToString() => Text;
}

internal static class Ui
{
    public static ComboBox Combo<T>(params Item<T>[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        c.Items.AddRange(items);
        return c;
    }

    public static void Select<T>(ComboBox c, T value, string? fallbackText = null)
    {
        foreach (var o in c.Items)
            if (o is Item<T> it && EqualityComparer<T>.Default.Equals(it.Value, value)) { c.SelectedItem = o; return; }
        if (fallbackText is not null)
        {
            var extra = new Item<T>(fallbackText, value);
            c.Items.Add(extra);
            c.SelectedItem = extra;
        }
    }

    public static T Value<T>(ComboBox c) => c.SelectedItem is Item<T> it ? it.Value : default!;

    /// <summary>Two-column grid: label | control. Rows grow with content.</summary>
    public static TableLayoutPanel Grid()
    {
        var g = new TableLayoutPanel
        {
            ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top, Padding = new Padding(10, 6, 10, 6),
        };
        g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return g;
    }

    public static void Row(TableLayoutPanel g, string label, Control c)
    {
        g.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 16, 3) });
        c.Anchor = AnchorStyles.Left;
        g.Controls.Add(c);
    }

    /// <summary>A full-width row (heading or note) spanning both columns.</summary>
    public static Label Span(TableLayoutPanel g, string text, bool heading = false)
    {
        var l = new Label
        {
            Text = text, AutoSize = true, MaximumSize = new Size(520, 0),
            Margin = new Padding(3, heading ? 14 : 4, 3, 4),
        };
        if (heading) l.Font = new Font(l.Font, FontStyle.Bold);
        g.Controls.Add(l);
        g.SetColumnSpan(l, 2);
        return l;
    }

    public static Button ColorButton()
    {
        var b = Theme.Keep(new Button { Width = 64, Height = 26, FlatStyle = FlatStyle.Flat, Text = "" }); // its colour is the setting
        b.Click += (_, _) =>
        {
            using var d = new ColorDialog { Color = b.BackColor, FullOpen = true, AnyColor = true };
            if (d.ShowDialog(b.FindForm()) == DialogResult.OK) b.BackColor = ColorUtil.Plain(d.Color);
        };
        return b;
    }

    public static Button Button(string text, EventHandler onClick)
    {
        var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 2, 8, 2), Margin = new Padding(6) };
        b.Click += onClick;
        return b;
    }
}

/// <summary>Horizontal slider with its current value shown next to it.</summary>
internal sealed class LabeledSlider : FlowLayoutPanel
{
    private readonly Label _label = new() { AutoSize = true, Margin = new Padding(4, 8, 0, 0) };
    private readonly Func<int, string> _format;
    public TrackBar Bar { get; }
    public event EventHandler? ValueChanged;

    public LabeledSlider(int min, int max, Func<int, string>? format = null, int width = 220)
    {
        _format = format ?? (v => v.ToString());
        AutoSize = true; WrapContents = false; Margin = new Padding(0);
        Bar = new TrackBar
        {
            Minimum = min, Maximum = max, TickStyle = TickStyle.None, AutoSize = false,
            Width = width, Height = 32, LargeChange = Math.Max(1, (max - min) / 10), SmallChange = 1,
            BackColor = Theme.Page, // match the tab page instead of a grey box
        };
        Bar.ValueChanged += (_, _) => { _label.Text = _format(Bar.Value); ValueChanged?.Invoke(this, EventArgs.Empty); };
        Controls.Add(Bar);
        Controls.Add(_label);
        _label.Text = _format(Bar.Value);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => Bar.Value;
        set => Bar.Value = Math.Clamp(value, Bar.Minimum, Bar.Maximum);
    }
}

/// <summary>
/// Invisible top-level window that receives WM_DEVICECHANGE broadcasts (message-only windows don't),
/// and a "show settings" message from a second launch of GearTray.
/// </summary>
internal sealed class DeviceChangeWindow : NativeWindow, IDisposable
{
    private const string Caption = "GearTray device watcher";
    private const int WM_DEVICECHANGE = 0x0219, WM_POWERBROADCAST = 0x0218, PBT_POWERSETTINGCHANGE = 0x8013;
    private const int WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016;
    private const int WM_SHOW_SETTINGS = 0x8000 + 0x47; // WM_APP + 0x47
    private const int WM_EXIT = 0x8000 + 0x48;          // from an (elevated) installer replacing the exe
    private const int WM_COPYDATA = 0x004A;             // a command with an argument, from the command line
    private const int WM_WRITE_STATUS = 0x8000 + 0x49;  // --status: write status.json (any program may ask)
    private static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
    private readonly Action _onChange, _onShow, _onExit;
    private readonly Action<bool> _onDisplay;
    private readonly Action<bool>? _onSessionEnd;
    private readonly Func<int, string, int>? _onCommand;
    private readonly IntPtr _powerNotify;

    /// <summary>Commands the command line sends the running GearTray (--export-settings, --import-settings, --status).</summary>
    public const int CommandExportSettings = 1, CommandImportSettings = 2, CommandWriteStatus = 3;
    /// <summary>What the running GearTray answers; below zero, what SendCommand found before it could ask.</summary>
    public const int Done = 1, FileProblem = 2, NotSettings = 3, UnknownCommand = 4, NotRunning = -1, Refused = -2, NoAnswer = -3;
    /// <summary>The answer to --status: where status.json was written (the folder of the settings GearTray runs with).</summary>
    public const int StatusInDataFolder = 5, StatusInUserFolder = 6;
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutPlain(IntPtr hwnd, uint msg, IntPtr w, IntPtr l, uint flags, uint timeoutMs, out IntPtr result);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint msg, IntPtr w, ref COPYDATASTRUCT l, uint flags, uint timeoutMs, out IntPtr result);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint msg, uint action, IntPtr changeInfo);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ChangeWindowMessageFilter(uint msg, uint flag);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string name);
    private static readonly uint WM_TASKBARCREATED = RegisterWindowMessageW("TaskbarCreated");

    /// <summary>Raised when Explorer's taskbar has (re)started: tray icons have to be added again.</summary>
    public event Action? TaskbarCreated;
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? className, string title);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern unsafe bool QueryFullProcessImageNameW(IntPtr process, uint flags, char* name, ref uint size);

    /// <summary>
    /// The running GearTray's window, or zero. Any program can give a window this title, and then an update would ask that
    /// program to exit while GearTray runs on: so the window's program has to be GearTray, the installed one before others.
    /// </summary>
    private static unsafe IntPtr FindRunning()
    {
        IntPtr other = IntPtr.Zero;
        char* name = stackalloc char[1024];
        for (IntPtr h = FindWindowExW(IntPtr.Zero, IntPtr.Zero, null, Caption); h != IntPtr.Zero; h = FindWindowExW(IntPtr.Zero, h, null, Caption))
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == (uint)Environment.ProcessId) continue; // another GearTray than this one
            IntPtr process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (process == IntPtr.Zero) continue;
            uint size = 1024;
            string exe = QueryFullProcessImageNameW(process, 0, name, ref size) ? new string(name, 0, (int)size) : "";
            CloseHandle(process);
            if (Elevation.IsInstalledExe(exe.Length > 0 ? exe : "?")) return h;
            // One run from a build folder, or as "dotnet GearTray.dll".
            if (other == IntPtr.Zero && Path.GetFileName(exe).ToLowerInvariant() is "geartray.exe" or "dotnet.exe") other = h;
        }
        return other;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, in Guid setting, int flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

    /// <param name="onDisplay">Called with false when the displays turn off, true when they come back.</param>
    /// <param name="onExit">Called when an installer asks this instance to exit so it can replace the exe.</param>
    /// <param name="onSessionEnd">
    /// Windows is about to shut down, restart or sign out: called with false when it asks (it may still be cancelled),
    /// then with true when it's certain. Windows ends the process soon after, without a normal exit.
    /// </param>
    /// <param name="onCommand">
    /// A command from the command line (CommandExportSettings, CommandImportSettings) with its argument; returns the
    /// answer (Done, FileProblem, NotSettings, UnknownCommand). Runs on this window's thread, the UI thread.
    /// </param>
    public DeviceChangeWindow(Action onChange, Action onShow, Action<bool> onDisplay, Action onExit, Action<bool>? onSessionEnd = null,
                              Func<int, string, int>? onCommand = null)
    {
        _onChange = onChange;
        _onShow = onShow;
        _onDisplay = onDisplay;
        _onExit = onExit;
        _onSessionEnd = onSessionEnd;
        _onCommand = onCommand;
        CreateHandle(new CreateParams { Caption = Caption });
        // Let a non-elevated second launch reach this (possibly elevated) window. WM_EXIT stays blocked for
        // non-elevated senders: only an installer running as administrator may close an elevated GearTray. So does
        // WM_COPYDATA: an imported settings file can hold macros an elevated GearTray types, so only a command line
        // with admin rights may hand it one. WM_WRITE_STATUS is let through like WM_SHOW_SETTINGS: it carries nothing,
        // and only has GearTray write status.json into its own folder.
        ChangeWindowMessageFilterEx(Handle, WM_SHOW_SETTINGS, 1 /* MSGFLT_ALLOW */, IntPtr.Zero);
        ChangeWindowMessageFilterEx(Handle, WM_WRITE_STATUS, 1 /* MSGFLT_ALLOW */, IntPtr.Zero);
        // Explorer (not elevated) announces a restarted taskbar with "TaskbarCreated"; Windows keeps that from an
        // elevated GearTray unless it's let through, and the tray icon would then stay gone until GearTray restarts.
        // Let through for this window and for the tray icon's own (process-wide; that window belongs to WinForms).
        ChangeWindowMessageFilterEx(Handle, WM_TASKBARCREATED, 1 /* MSGFLT_ALLOW */, IntPtr.Zero);
        ChangeWindowMessageFilter(WM_TASKBARCREATED, 1 /* MSGFLT_ADD */);
        _powerNotify = RegisterPowerSettingNotification(Handle, GUID_CONSOLE_DISPLAY_STATE, 0 /* window handle */);
    }

    protected override unsafe void WndProc(ref Message m)
    {
        if (m.Msg == WM_DEVICECHANGE) _onChange();
        else if (m.Msg == WM_SHOW_SETTINGS) _onShow();
        else if (m.Msg == WM_EXIT) _onExit();
        else if (m.Msg == WM_COPYDATA && m.LParam != IntPtr.Zero)
        {
            var cds = (COPYDATASTRUCT*)m.LParam;
            string arg = cds->lpData != IntPtr.Zero && cds->cbData > 0 ? new string((char*)cds->lpData, 0, cds->cbData / 2) : "";
            try { m.Result = _onCommand?.Invoke((int)cds->dwData, arg) ?? UnknownCommand; }
            catch (Exception ex) { Log.Error("Command from the command line", ex); m.Result = FileProblem; }
            return;
        }
        else if (m.Msg == WM_WRITE_STATUS)
        {
            try { m.Result = _onCommand?.Invoke(CommandWriteStatus, "") ?? UnknownCommand; }
            catch (Exception ex) { Log.Error("Status for the command line", ex); m.Result = FileProblem; }
            return;
        }
        else if ((uint)m.Msg == WM_TASKBARCREATED && WM_TASKBARCREATED != 0) TaskbarCreated?.Invoke();
        else if (m.Msg == WM_QUERYENDSESSION) _onSessionEnd?.Invoke(false);           // DefWindowProc answers "yes, go ahead"
        else if (m.Msg == WM_ENDSESSION && m.WParam != IntPtr.Zero) _onSessionEnd?.Invoke(true);
        else if (m.Msg == WM_POWERBROADCAST && (int)m.WParam == PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
        {
            // POWERBROADCAST_SETTING: GUID, DWORD length, data (0 = off, 1 = on, 2 = dimmed)
            var setting = *(Guid*)m.LParam;
            if (setting == GUID_CONSOLE_DISPLAY_STATE) _onDisplay(*(int*)((byte*)m.LParam + 20) != 0);
        }
        base.WndProc(ref m);
    }

    /// <summary>Whether another GearTray runs (its window is there).</summary>
    public static bool IsRunning() => FindRunning() != IntPtr.Zero;

    /// <summary>The running GearTray's process, or 0.</summary>
    public static int RunningPid()
    {
        var h = FindRunning();
        if (h == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(h, out uint pid);
        return (int)pid;
    }

    /// <summary>Ask the already running GearTray to open its settings window.</summary>
    public static bool SignalRunningInstance()
    {
        var h = FindRunning();
        return h != IntPtr.Zero && PostMessageW(h, WM_SHOW_SETTINGS, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>
    /// Hand the running GearTray a command and wait for its answer (Done, FileProblem, NotSettings, UnknownCommand), or
    /// NotRunning, Refused (Windows kept it away: GearTray has admin rights and this process doesn't) or NoAnswer.
    /// </summary>
    public static unsafe int SendCommand(int command, string arg, out int pid)
    {
        pid = 0;
        var h = FindRunning();
        if (h == IntPtr.Zero) return NotRunning;
        GetWindowThreadProcessId(h, out uint p);
        pid = (int)p;
        fixed (char* text = arg)
        {
            var cds = new COPYDATASTRUCT { dwData = command, cbData = arg.Length * 2, lpData = (IntPtr)text };
            if (SendMessageTimeoutW(h, WM_COPYDATA, IntPtr.Zero, ref cds, 0x0002 /* SMTO_ABORTIFHUNG */, 30_000, out IntPtr result) == IntPtr.Zero)
                return System.Runtime.InteropServices.Marshal.GetLastWin32Error() == 5 /* access denied */ ? Refused : NoAnswer;
            return (int)result;
        }
    }

    /// <summary>
    /// --status: ask the running GearTray to write status.json, and wait for it (StatusInDataFolder or
    /// StatusInUserFolder says where), or NotRunning, NoAnswer, or what an older GearTray answers (0).
    /// </summary>
    public static int RequestStatus(out int pid)
    {
        pid = 0;
        var h = FindRunning();
        if (h == IntPtr.Zero) return NotRunning;
        GetWindowThreadProcessId(h, out uint p);
        pid = (int)p;
        if (SendMessageTimeoutPlain(h, WM_WRITE_STATUS, IntPtr.Zero, IntPtr.Zero, 0x0002 /* SMTO_ABORTIFHUNG */, 10_000, out IntPtr result) == IntPtr.Zero)
            return System.Runtime.InteropServices.Marshal.GetLastWin32Error() == 5 ? Refused : NoAnswer;
        return (int)result;
    }

    /// <summary>
    /// Ask another running GearTray to exit (it restores the base-station screen and stops effects on the way out) and
    /// wait for it. True when none is running any more.
    /// </summary>
    public static bool AskRunningInstanceToExit(int timeoutMs)
    {
        var h = FindRunning();
        if (h == IntPtr.Zero) return true;
        GetWindowThreadProcessId(h, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId) return true;
        System.Diagnostics.Process p;
        try { p = System.Diagnostics.Process.GetProcessById((int)pid); }
        catch (ArgumentException) { return true; }
        using (p)
        {
            PostMessageW(h, WM_EXIT, IntPtr.Zero, IntPtr.Zero);
            return p.WaitForExit(timeoutMs);
        }
    }

    public void Dispose()
    {
        if (_powerNotify != IntPtr.Zero) UnregisterPowerSettingNotification(_powerNotify);
        DestroyHandle();
    }
}
