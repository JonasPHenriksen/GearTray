using GearTray.Util;

namespace GearTray.UI;

/// <summary>The mouse's or the headset's part of a backup: what would change, or why it can't be put back now.</summary>
internal sealed record DevicePart(string Title, IReadOnlyList<string> Changes, string? Unavailable = null);

/// <summary>
/// Import settings and Restore, before anything is taken: what to put back, and what would change. In full what the file
/// would have GearTray type and press: any program can change a file in your folders, and GearTray types with admin
/// rights; a list cut short would be the place to hide something, so it scrolls instead.
/// </summary>
internal sealed class ImportForm : Form
{
    protected override void OnLoad(EventArgs e)
    {
        Theme.Apply(this);
        base.OnLoad(e);
    }

    private readonly CheckBox _settings, _mouse, _headset;
    private readonly Button _take = new() { Text = "Put back", AutoSize = true, DialogResult = DialogResult.OK };

    public bool TakeSettings => _settings.Checked;
    public bool TakeMouse => _mouse.Checked;
    public bool TakeHeadset => _headset.Checked;

    /// <param name="file">What it's called in the question ("GearTray settings.json", "the backup of 23 December, 14:32").</param>
    /// <param name="changes">What would change in GearTray's own settings.</param>
    /// <param name="mouse">Null: the file has nothing for the mouse.</param>
    public ImportForm(string file, AppSettings settings, IReadOnlyList<SettingFix> fixes, IReadOnlyList<string> changes, DevicePart? mouse, DevicePart? headset)
    {
        Text = "Put settings back";
        Font = SystemFonts.MessageBoxFont ?? Font;
        AutoScaleMode = AutoScaleMode.Font;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = Logo.CreateIcon();
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var rows = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        void Say(string text) => rows.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(3, 4, 3, 6) });
        void List(IEnumerable<string> lines, int height) => rows.Controls.Add(new TextBox
        {
            Text = string.Join(Environment.NewLine, lines), Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical,
            Width = 560, Height = height, Margin = new Padding(3, 0, 3, 8), TabStop = false,
        });
        CheckBox Part(string title, IReadOnlyList<string> changes, string? unavailable)
        {
            // Nothing to choose: a line of text, which stays readable (a box that can't be ticked goes nearly black in the dark look).
            if (unavailable is not null || changes.Count == 0) { Say($"{title}: {unavailable ?? "nothing would change"}."); return new CheckBox(); }
            var box = new CheckBox
            {
                Text = $"{title}: {(changes.Count == 1 ? "1 change" : $"{changes.Count} changes")}", AutoSize = true, MaximumSize = new Size(560, 0),
                Checked = true, Margin = new Padding(3, 6, 3, 4),
            };
            box.CheckedChanged += (_, _) => _take.Enabled = _settings!.Checked || _mouse!.Checked || _headset!.Checked;
            rows.Controls.Add(box);
            List(changes, Math.Min(110, 26 + 18 * changes.Count));
            return box;
        }

        Say($"What should be put back from {file}? The current settings are replaced; make a backup first if you may want them again.");
        _settings = Part("GearTray's own settings (GearTray restarts)", changes, null);
        var keys = KeysIn(settings);
        if (keys.Count > 0)
        {
            Say($"They have {(keys.Count == 1 ? "this macro or key remap" : $"these {keys.Count} macros and key remaps")}. Choose Cancel if any of them isn't yours:");
            List(keys, 120);
        }
        if (fixes.Count > 0)
        {
            Say(fixes.Count == 1 ? "One value in the file can't be used and is put right:" : $"{fixes.Count} values in the file can't be used and are put right:");
            List(fixes.Select(f => f.ToString()), 70);
        }
        _mouse = Device(mouse);
        _headset = Device(headset);
        CheckBox Device(DevicePart? part) => part is null ? new CheckBox() : Part(part.Title, part.Changes, part.Unavailable);
        if (mouse is null && headset is null) Say("The file has nothing for the mouse and headset, so they stay as they are.");

        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        rows.Controls.Add(Section.Line(_take, cancel));
        Controls.Add(rows);
        _take.Enabled = _settings.Checked || _mouse.Checked || _headset.Checked;
        CancelButton = cancel;
        AcceptButton = keys.Count > 0 ? cancel : _take; // Enter pressed without reading mustn't take macros
        ActiveControl = keys.Count > 0 || !_take.Enabled ? cancel : _take;
    }

    /// <summary>The macros that type or press keys, and the key remaps, a line each and whole.</summary>
    internal static List<string> KeysIn(AppSettings s) =>
        s.KeyboardFeatures.Macros.Where(m => !m.IsScreenAction && m.HasAction).Select(m =>
                $"{(m.Enabled ? "" : "(off) ")}{m.TriggerName} ({m.Name}): " + (string.IsNullOrEmpty(m.Text)
                    ? "presses " + string.Join(" ", m.Steps.Where(k => !k.Up).Select(k => Input.KeyNames.Name(k.Vk)))
                    : $"types “{m.Text.ReplaceLineEndings(" ⏎ ")}”"))
            .Concat(s.KeyboardFeatures.Remaps.Select(r => r.ToString())).ToList();
}
