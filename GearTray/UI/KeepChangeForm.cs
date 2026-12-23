namespace GearTray.UI;

/// <summary>
/// "Keep 144 Hz?" after a new refresh rate: without an answer within 15 seconds it goes back, so a screen that shows
/// nothing at that rate can't be left dark. Only pressing Keep keeps it: moving the mouse doesn't, since that's what
/// anybody does in front of a black screen.
/// </summary>
internal sealed class KeepChangeForm : Form
{
    public const int Seconds = 15;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private readonly Label _left = new() { AutoSize = true, Margin = new Padding(3, 2, 3, 10) };
    private readonly long _deadline = Environment.TickCount64 + Seconds * 1000;

    protected override void OnLoad(EventArgs e)
    {
        Theme.Apply(this);
        base.OnLoad(e);
    }

    /// <param name="over">Whether the question has answered itself (a screen key went back already).</param>
    public KeepChangeForm(string now, string back, Func<bool> over)
    {
        Text = "GearTray";
        Font = SystemFonts.MessageBoxFont ?? Font;
        AutoScaleMode = AutoScaleMode.Font;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = Logo.CreateIcon();
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);
        var rows = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        rows.Controls.Add(new Label { Text = $"Keep {now}?", AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(3, 2, 3, 6) });
        rows.Controls.Add(_left);
        var keep = new Button { Text = "Keep", AutoSize = true, DialogResult = DialogResult.OK };
        var revert = new Button { Text = "Go back", AutoSize = true, DialogResult = DialogResult.Cancel };
        rows.Controls.Add(Section.Line(keep, revert));
        Controls.Add(rows);
        CancelButton = revert;
        ActiveControl = revert; // Enter pressed blindly goes back too
        void Count()
        {
            long left = _deadline - Environment.TickCount64;
            if (left <= 0 || over()) { DialogResult = DialogResult.Cancel; Close(); return; }
            _left.Text = $"Without an answer it goes back to {back} in {(int)Math.Ceiling(left / 1000.0)} seconds.";
        }
        Count();
        _timer.Tick += (_, _) => Count();
        _timer.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
