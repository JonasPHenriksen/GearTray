using System.Runtime.InteropServices;
using GearTray.Util;

namespace GearTray.UI;

/// <summary>
/// After the "switch to the other screen" key: a small notice at the bottom of the screen now showing. Any mouse
/// movement or key press keeps the new screen (the notice just goes away); with no input for 15 seconds GearTray
/// switches back, so a monitor that's switched off (or shows nothing) can't leave the PC without a picture.
/// Never takes the focus from the game or program in front.
/// </summary>
internal sealed class KeepScreenNotice : Form
{
    public const int Seconds = 15;

    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    private readonly Label _title = new() { Text = "Keep this screen?", AutoSize = true };
    private readonly Label _body = new() { AutoSize = true };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private readonly string _back;
    private readonly Action? _revert;
    private readonly uint _since;      // input after this tick (the switch key's own release excluded) keeps it
    private readonly long _deadline;
    private bool _done;

    /// <summary>When a mouse movement or key press kept the screen (Environment.TickCount64), or null.</summary>
    public long? KeptAt { get; private set; }

    /// <param name="back">Name of the screen it goes back to.</param>
    /// <param name="since">Environment.TickCount when the switch finished: input after it keeps the screen.</param>
    /// <param name="revert">Switches back (called once, on the UI thread, when nobody answered). Null: preview only.</param>
    public KeepScreenNotice(string back, uint since, Action? revert)
    {
        _back = back;
        _revert = revert;
        _since = since;
        _deadline = Environment.TickCount64 + Seconds * 1000;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Theme.Page;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _title.Font = new Font("Segoe UI Semibold", 11f);
        _title.ForeColor = Theme.Text;
        _title.Margin = Padding.Empty;
        _body.Font = new Font("Segoe UI", 9.5f);
        _body.ForeColor = Theme.Dim;
        _body.Margin = new Padding(0, 4, 0, 0);
        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Color.Transparent,
            Margin = Padding.Empty, Padding = new Padding(16, 12, 20, 14),
        };
        stack.Controls.Add(_title);
        stack.Controls.Add(_body);
        Controls.Add(stack);
        UpdateText(Seconds);
        _timer.Tick += (_, _) => Check();
    }

    /// <summary>Shows it at the bottom middle of the screen now in use, without taking the focus.</summary>
    public void ShowOnPrimary()
    {
        if (InputSinceSwitch())
        {
            // Already moved the mouse while Windows was still settling: kept, no need to ask.
            _done = true;
            KeptAt = Environment.TickCount64;
            Log.Info("Screen switch kept");
            Dispose();
            return;
        }
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
        var size = PreferredSize;
        Location = new Point(area.Left + (area.Width - size.Width) / 2, area.Bottom - size.Height - 48);
        Show();
        _timer.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08 /* TOPMOST */ | 0x80 /* TOOLWINDOW */ | 0x08000000 /* NOACTIVATE */;
            return cp;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Line);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    private void UpdateText(int left) =>
        _body.Text = $"Move the mouse or press a key to keep it.\nGoing back to {_back} in {left} s.";

    private bool InputSinceSwitch()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) && unchecked((int)(info.dwTime - _since)) > 0;
    }

    /// <summary>Diagnostics (--switch-notice-preview): the notice as it looks, without showing it.</summary>
    public Bitmap Render()
    {
        Location = new Point(-5000, -5000);
        Show();
        var size = PreferredSize;
        Size = size;
        var bmp = new Bitmap(size.Width, size.Height);
        DrawToBitmap(bmp, new Rectangle(Point.Empty, size));
        _done = true;
        Close();
        return bmp;
    }

    private void Check()
    {
        if (_done) return;
        if (InputSinceSwitch())
        {
            KeptAt = Environment.TickCount64;
            Finish();
            Log.Info("Screen switch kept");
            return;
        }
        long left = _deadline - Environment.TickCount64;
        if (left > 0) { UpdateText((int)Math.Ceiling(left / 1000.0)); return; }
        Finish();
        Log.Info($"Screen switch: no input for {Seconds} s, going back to {_back}");
        _revert?.Invoke();
    }

    /// <summary>Closes it without switching back (another switch came, or GearTray exits).</summary>
    public void Finish()
    {
        if (_done) return;
        _done = true;
        _timer.Stop();
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
