using GearTray.Util;

namespace GearTray.UI.Tabs;

/// <summary>Startup, tray icon, which tabs/blocks are shown, files, about.</summary>
internal sealed class GeneralTab : SettingsTab
{
    private readonly CheckBox _startup = new() { Text = "Start GearTray when I sign in, with admin rights (needed for the keyboard)", AutoSize = true };
    private readonly ComboBox _trayBattery = Ui.Combo(
        new Item<TrayBatterySource>("Lowest of mouse, headset and controller", TrayBatterySource.Lowest),
        new("Mouse", TrayBatterySource.Mouse), new("Headset", TrayBatterySource.Headset), new("Controller", TrayBatterySource.Controller));
    private readonly NumericUpDown _lowPct = new() { Minimum = 5, Maximum = 50, Width = 70 };
    private readonly CheckBox _lowNotify = new() { Text = "Show a notification", AutoSize = true };
    private readonly CheckedListBox _shown = new() { Width = 420, Height = 300, CheckOnClick = true, IntegralHeight = false };
    private bool _filling;

    private sealed record Entry(string Id, string Text)
    {
        public override string ToString() => Text;
    }

    public GeneralTab(SettingsForm form, TrayContext tray) : base(form, tray, "general", "General")
    {
        Info.Text = Elevation.IsAdmin
            ? "GearTray is running with admin rights."
            : "GearTray is running without admin rights. " + Elevation.WithoutAdminNote;

        var startup = AddSection("startup", "Startup");
        startup.Span(_startup);
        _ = ReadStartupAsync();
        _startup.Click += async (_, _) =>
        {
            // Off the UI thread: from a GearTray that isn't installed, this installs it, and the installer asks this very
            // GearTray to exit and waits for that. (It then starts the installed one.)
            _startupClicked = true;
            bool want = _startup.Checked;
            _startup.Enabled = false;
            Status(want ? "Setting up GearTray's start at sign-in…" : "Removing GearTray's start at sign-in…");
            var (ok, exists) = await Task.Run(() => (Tray.SetStartup(want), Elevation.StartupTaskExists()));
            if (_startup.IsDisposed) return;
            _startup.Enabled = true;
            _startup.Checked = exists;
            Status(!ok ? "The startup task wasn't changed." :
                want ? "GearTray will start with Windows, with admin rights." : "GearTray won't start with Windows anymore.");
        };

        var trayIcon = AddSection("tray", "Tray icon and battery warnings");
        _trayBattery.Width = 300;
        Ui.Select(_trayBattery, Tray.Settings.TrayBattery);
        _trayBattery.SelectedIndexChanged += (_, _) => { Tray.Settings.TrayBattery = Ui.Value<TrayBatterySource>(_trayBattery); Tray.SaveSettings(); };
        trayIcon.Row("Battery shown in the icon", _trayBattery);
        _lowPct.Value = Math.Clamp(Tray.Settings.LowBatteryPercent, 5, 50);
        _lowPct.ValueChanged += (_, _) => { Tray.Settings.LowBatteryPercent = (int)_lowPct.Value; Tray.SaveSettingsSoon(); };
        trayIcon.Row("Low battery below (%)", _lowPct);
        _lowNotify.Checked = Tray.Settings.LowBatteryNotifications;
        _lowNotify.CheckedChanged += (_, _) => { Tray.Settings.LowBatteryNotifications = _lowNotify.Checked; Tray.SaveSettings(); };
        trayIcon.Row("When a battery is low", _lowNotify);

        var shown = AddSection("shown", "Shown in the settings window", canHide: false); // hidden, nothing could bring it back
        shown.Span(_shown);
        shown.Span(Ui.Button("Show everything again", (_, _) => Form.ShowEverything()));
        shown.Note("Untick what you don't use. Hidden blocks also leave the tray menu. Every block's “hide” link does the same.");
        _shown.ItemCheck += (_, e) =>
        {
            if (_filling || _shown.Items[e.Index] is not Entry entry) return;
            bool visible = e.NewValue == CheckState.Checked;
            BeginInvokeSafe(() => Form.SetVisible(entry.Id, visible));
        };

        var files = AddSection("files", "Files");
        files.Span(Section.Line(
            Ui.Button("Open log", (_, _) => Open(Log.FilePath)),
            Ui.Button("Open settings folder", (_, _) => Open(Log.Directory))));
        if (Elevation.IsAdmin)
            files.Note($"With admin rights, GearTray keeps its settings and log in {Log.Directory}, where only administrators " +
                       "can change them. They open with your normal rights, so you can read them there but not edit them.");

        var settingsFile = AddSection("settingsfile", "Settings file");
        settingsFile.Span(Section.Line(
            Ui.Button("Export settings…", (_, _) => ExportSettings()),
            Ui.Button("Import settings…", (_, _) => ImportSettings())));
        settingsFile.Note("Export saves all of GearTray's settings into a file you keep: keyboard lighting, macros and screen keys, shortcuts, " +
                          "program profiles, the tablet, the base-station screen (weather place included), notifications and what the history " +
                          "records. Import puts them back, for example after installing GearTray on a new PC, and restarts GearTray to use them. " +
                          "Most mouse and headset settings (DPI, EQ and so on) are kept in the devices themselves, so they aren't in the file.");

        var about = AddSection("about", "About");
        about.Note($"GearTray {Application.ProductVersion}. Device protocols follow these open-source projects: G-Helper and libratbag (ROG mouse), " +
                   "OpenRazer and OpenRGB (Razer keyboard), HeadsetControl, Linux-Arctis-Manager, arctis-omni-linux and ggoled (Arctis headset), " +
                   "OpenTabletDriver and Linux's wacom driver (Wacom tablet). " +
                   "The Xbox controller goes through XInput, which is part of Windows. GearTray only sends commands those projects use, and never talks to the motherboard.");
    }

    private bool _startupClicked;

    /// <summary>
    /// Asking Windows runs schtasks.exe, so it's done off the UI thread and the box is set when the answer comes (setting
    /// Checked doesn't raise Click, the box's own handler). Not if the window has closed meanwhile, or the box was
    /// clicked (its handler has set the newer answer).
    /// </summary>
    private async Task ReadStartupAsync()
    {
        bool exists;
        try { exists = await Task.Run(Elevation.StartupTaskExists); }
        catch (Exception ex) { Log.Warn("Startup task check: " + ex.Message); return; }
        if (_startup.IsDisposed || _startupClicked) return;
        _startup.Checked = exists;
    }

    private void BeginInvokeSafe(Action a)
    {
        if (Page.IsHandleCreated) Page.BeginInvoke(a); else a();
    }

    /// <summary>Rebuild the list of tabs and blocks with their current visibility.</summary>
    public void FillVisibility(IEnumerable<SettingsTab> tabs)
    {
        _filling = true;
        int top = _shown.TopIndex, selected = _shown.SelectedIndex;
        _shown.BeginUpdate();
        try
        {
            _shown.Items.Clear();
            foreach (var tab in tabs)
            {
                // This tab itself always shows, and so does the block with this list.
                if (tab != this) _shown.Items.Add(new Entry($"tab.{tab.Key}", $"{tab.Title} tab"), !Tray.Settings.IsHidden($"tab.{tab.Key}"));
                foreach (var s in tab.Sections.Where(s => s.Id != "general.shown"))
                    _shown.Items.Add(new Entry(s.Id, tab != this ? $"      {s.Title}" : $"{tab.Title}: {s.Title}"), !Tray.Settings.IsHidden(s.Id));
            }
            // The list is made anew after every tick: back to where it was scrolled.
            if (selected >= 0 && selected < _shown.Items.Count) _shown.SelectedIndex = selected;
            if (top >= 0 && top < _shown.Items.Count) _shown.TopIndex = top;
        }
        finally { _shown.EndUpdate(); _filling = false; }
    }

    protected override Task LoadAsync() => Task.CompletedTask;

    private static string Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    /// <summary>All settings into a file the user picks (the same JSON as settings.json).</summary>
    private void ExportSettings()
    {
        using var dlg = new SaveFileDialog
        {
            Title = "Export GearTray's settings",
            Filter = "GearTray settings (*.json)|*.json",
            FileName = $"GearTray settings {DateTime.Now:yyyy-MM-dd}.json",
            InitialDirectory = Documents,
            OverwritePrompt = true,
        };
        if (dlg.ShowDialog(Page.FindForm()) != DialogResult.OK) return;
        try
        {
            Tray.SaveSettingsIfPending(); // a change still waiting goes into the file too
            SettingsStore.Export(Tray.Settings, dlg.FileName);
            Log.Info($"Settings exported to {dlg.FileName}");
            Status($"Settings exported to {dlg.FileName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Settings export: " + ex.Message);
            Status("The settings couldn't be exported: " + ex.Message);
        }
    }

    /// <summary>Settings from a file the user picks, in place of all the current ones (GearTray restarts with them).</summary>
    private void ImportSettings()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Import GearTray's settings",
            Filter = "GearTray settings (*.json)|*.json|All files (*.*)|*.*",
            InitialDirectory = Documents,
        };
        if (dlg.ShowDialog(Page.FindForm()) != DialogResult.OK) return;
        AppSettings imported;
        List<SettingFix> fixes;
        try { imported = SettingsStore.Import<AppSettings>(dlg.FileName, out fixes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            string why = ex is System.Text.Json.JsonException ? "It isn't a GearTray settings file." : ex.Message;
            Log.Warn($"Settings import from {dlg.FileName}: {ex.Message}");
            MessageBox.Show(Page.FindForm(), $"{Path.GetFileName(dlg.FileName)} wasn't imported. {why}", "Import settings",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        foreach (var fix in fixes) Log.Warn($"Settings import from {dlg.FileName}: {fix}");
        using var ask = new ImportForm(Path.GetFileName(dlg.FileName), imported, fixes);
        if (ask.ShowDialog(Page.FindForm()) != DialogResult.OK) return;
        Tray.RestartWithSettings(imported);
    }

    /// <summary>Opens it with the user's normal rights, never GearTray's admin rights; else copies the path.</summary>
    private void Open(string path)
    {
        try { ShellOpen.Open(path); }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't open {path}: {ex.Message}");
            try { Clipboard.SetText(path); } catch (System.Runtime.InteropServices.ExternalException) { }
            Status($"Couldn't open it with your normal rights. The path is copied: {path}");
        }
    }
}
