using GearTray.Devices;
using GearTray.Input;
using GearTray.Util;

namespace GearTray.UI.Tabs;

/// <summary>
/// Wacom tablet: connection, battery, a live view of the pen and ExpressKeys, and GearTray as the pen's basic driver
/// (screen, proportions, left hand, side buttons).
/// </summary>
internal sealed class TabletTab : SettingsTab
{
    private readonly Label _model = new() { AutoSize = true };
    private readonly Label _area = new() { AutoSize = true };
    private readonly Label _battery = new() { AutoSize = true };
    private readonly Label _pen = new() { AutoSize = true, MaximumSize = new Size(440, 0) };
    private readonly Label _keys = new() { AutoSize = true };
    private readonly CheckBox _drive = new() { Text = "Move the cursor with the pen (GearTray works as the tablet's driver)", AutoSize = true };
    private readonly ComboBox _screen = Ui.Combo<string?>();
    private readonly CheckBox _proportions = new() { Text = "Keep proportions: circles stay round (a strip of the tablet goes unused)", AutoSize = true };
    private readonly CheckBox _leftHanded = new() { Text = "Left-handed: the tablet turned around, ExpressKeys on the right", AutoSize = true };
    private readonly ComboBox _lower = ButtonCombo(), _upper = ButtonCombo();
    private readonly Label _driverNote;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 50 };
    private bool _loading = true; // until the settings are filled in: a click before that would save the empty boxes

    public TabletTab(SettingsForm form, TrayContext tray) : base(form, tray, "tablet", "Tablet")
    {
        var status = AddSection("status", "Connection and battery");
        status.Row("Tablet", _model);
        status.Row("Active area", _area);
        status.Row("Battery", _battery);
        status.Row("Pen", _pen);
        status.Row("ExpressKeys", _keys);

        var pen = AddSection("pen", "Pen");
        pen.Span(_drive);
        pen.Row("Tablet area is", _screen);
        pen.Span(_proportions);
        pen.Span(_leftHanded);
        pen.Row("Lower side button", _lower);
        pen.Row("Upper side button", _upper);
        _driverNote = pen.Note("");
        pen.Note("The tablet covers the chosen screen: hold the pen over it to move the cursor there, touch to click. " +
                 "Apps see a mouse, so there's no pressure or tilt in drawing apps, and the ExpressKeys do nothing yet. " +
                 "Works by USB cable without Wacom's driver; with Wacom's driver installed, GearTray leaves the pen to it.");

        _screen.Width = 300;
        _drive.CheckedChanged += (_, _) => Changed();
        _screen.SelectedIndexChanged += (_, _) => Changed();
        _proportions.CheckedChanged += (_, _) => Changed();
        _leftHanded.CheckedChanged += (_, _) => Changed();
        _lower.SelectedIndexChanged += (_, _) => Changed();
        _upper.SelectedIndexChanged += (_, _) => Changed();
        _timer.Tick += (_, _) => ShowLive();
        AddButton("Refresh", Load);
    }

    private static ComboBox ButtonCombo() => Ui.Combo(
        new Item<PenButtonAction>("Right click", PenButtonAction.RightClick),
        new Item<PenButtonAction>("Middle click", PenButtonAction.MiddleClick),
        new Item<PenButtonAction>("Left click", PenButtonAction.LeftClick),
        new Item<PenButtonAction>("Back", PenButtonAction.Back),
        new Item<PenButtonAction>("Forward", PenButtonAction.Forward),
        new Item<PenButtonAction>("Nothing", PenButtonAction.Nothing));

    private WacomIntuos? Tablet => Tray.Devices.Get<WacomIntuos>();

    protected override Task LoadAsync()
    {
        _loading = true;
        try
        {
            var t = Tray.Settings.Tablet;
            _screen.Items.Clear();
            _screen.Items.Add(new Item<string?>("The main screen", null));
            // Numbered left to right, as the screen keys number them.
            int n = 0;
            foreach (var s in Screen.AllScreens.OrderBy(s => s.Bounds.Left).ThenBy(s => s.Bounds.Top))
                _screen.Items.Add(new Item<string?>($"Screen {++n}: {s.Bounds.Width}×{s.Bounds.Height}{(s.Primary ? " (main)" : "")}", s.DeviceName));
            _screen.Items.Add(new Item<string?>("All screens together", TabletSettings.AllScreens));
            Ui.Select(_screen, t.Screen, fallbackText: t.Screen is null ? null : "A screen that isn't connected (the main one is used)");
            if (_screen.SelectedIndex < 0) _screen.SelectedIndex = 0;
            _drive.Checked = t.DrivePen;
            _proportions.Checked = t.KeepProportions;
            _leftHanded.Checked = t.LeftHanded;
            Ui.Select(_lower, t.LowerButton);
            Ui.Select(_upper, t.UpperButton);
        }
        finally { _loading = false; }

        bool wacom = WacomIntuos.WacomDriverInstalled;
        _driverNote.Text = wacom ? "Wacom's driver is installed, so it drives the pen and GearTray doesn't (two drivers would both move the cursor)." : "";
        _driverNote.Visible = wacom;
        var tablet = Tablet;
        if (tablet is not { Connected: true })
        {
            Info.Text = tablet?.Problem is { } p ? $"Wacom Intuos: {p}." : "No Wacom Intuos connected. Connect it by USB cable (Bluetooth isn't supported).";
            _model.Text = _area.Text = _battery.Text = "";
            _pen.Text = _keys.Text = "";
            EnableInputs(Body, false);
            return Task.CompletedTask;
        }
        EnableInputs(Body, true);
        if (wacom) EnableInputs(Body, false);
        Info.Text = $"Wacom {tablet.Detail}" + (tablet.DataMode is int mode and not 2 ? $" (data mode {mode}: the pen may not report)" : "");
        _model.Text = tablet.Model;
        _area.Text = $"{tablet.AreaText} ({tablet.MaxX} × {tablet.MaxY} points)";
        ShowLive();
        return Task.CompletedTask;
    }

    private void Changed()
    {
        if (_loading) return;
        var t = Tray.Settings.Tablet;
        t.DrivePen = _drive.Checked;
        t.Screen = Ui.Value<string?>(_screen);
        t.KeepProportions = _proportions.Checked;
        t.LeftHanded = _leftHanded.Checked;
        t.LowerButton = Ui.Value<PenButtonAction>(_lower);
        t.UpperButton = Ui.Value<PenButtonAction>(_upper);
        Tray.SaveSettings();
        Tray.ApplyTablet();
        Status(Tray.PenActive ? "The pen moves the cursor." : "The pen doesn't move the cursor.");
    }

    /// <summary>The pen and the keys as the tablet reports them now (every 50 ms while this tab is in front).</summary>
    private void ShowLive()
    {
        if (Tablet is not { Connected: true } t) return;
        var b = t.ReadBattery();
        _battery.Text = b is null ? "waiting for the tablet's report" : $"{b.Percent}%{(b.Charging ? " (charging)" : "")}";
        var p = t.LastPen;
        if (!p.InRange) _pen.Text = "out of range: hold the pen just above the tablet";
        else
        {
            var parts = new List<string> { $"x {p.X}, y {p.Y}" };
            parts.Add(p.Tip ? $"touching, pressure {p.Pressure * 100 / WacomIntuos.MaxPressure}%" : $"hovering (distance {p.Distance})");
            if (p.LowerButton) parts.Add("lower button");
            if (p.UpperButton) parts.Add("upper button");
            _pen.Text = string.Join(" · ", parts);
        }
        int keys = t.ExpressKeys;
        _keys.Text = keys == 0 ? "none held" : string.Join(", ", Enumerable.Range(0, 4).Where(i => (keys & 1 << i) != 0).Select(i => $"key {i + 1}"));
    }

    public override void Activated() => _timer.Start();
    public override void Deactivated() => _timer.Stop();
    public override void Closed() => _timer.Dispose();
}
