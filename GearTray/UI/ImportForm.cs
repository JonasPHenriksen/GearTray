using GearTray.Util;

namespace GearTray.UI;

/// <summary>
/// Import settings, before anything is taken: whether to replace the settings, and in full what the file would have
/// GearTray type and press. Any program can change a file in your folders, and GearTray types with admin rights; a list
/// cut short would be the place to hide something, so it scrolls instead.
/// </summary>
internal sealed class ImportForm : Form
{
    protected override void OnLoad(EventArgs e)
    {
        Theme.Apply(this);
        base.OnLoad(e);
    }

    public ImportForm(string file, AppSettings settings, IReadOnlyList<SettingFix> fixes)
    {
        Text = "Import settings";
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
        void List(IEnumerable<string> lines) => rows.Controls.Add(new TextBox
        {
            Text = string.Join(Environment.NewLine, lines), Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical,
            Width = 560, Height = 170, Margin = new Padding(3, 0, 3, 8), TabStop = false,
        });

        Say($"Replace all of GearTray's settings with the ones in {file}? GearTray restarts to use them. Export the current settings first if you may want them back.");
        var keys = KeysIn(settings);
        if (keys.Count > 0)
        {
            Say($"The file has {(keys.Count == 1 ? "this macro or key remap" : $"these {keys.Count} macros and key remaps")}. Choose Cancel if any of them isn't yours:");
            List(keys);
        }
        if (fixes.Count > 0)
        {
            Say(fixes.Count == 1 ? "One value in it can't be used and is put right:" : $"{fixes.Count} values in it can't be used and are put right:");
            List(fixes.Select(f => f.ToString()));
        }
        var import = new Button { Text = "Import", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        rows.Controls.Add(Section.Line(import, cancel));
        Controls.Add(rows);
        CancelButton = cancel;
        AcceptButton = keys.Count > 0 ? cancel : import; // Enter pressed without reading mustn't take macros
        ActiveControl = keys.Count > 0 ? cancel : import;
    }

    /// <summary>The macros that type or press keys, and the key remaps, a line each and whole.</summary>
    internal static List<string> KeysIn(AppSettings s) =>
        s.KeyboardFeatures.Macros.Where(m => !m.IsScreenAction && m.HasAction).Select(m =>
                $"{(m.Enabled ? "" : "(off) ")}{m.TriggerName} ({m.Name}): " + (string.IsNullOrEmpty(m.Text)
                    ? "presses " + string.Join(" ", m.Steps.Where(k => !k.Up).Select(k => Input.KeyNames.Name(k.Vk)))
                    : $"types “{m.Text.ReplaceLineEndings(" ⏎ ")}”"))
            .Concat(s.KeyboardFeatures.Remaps.Select(r => r.ToString())).ToList();
}
