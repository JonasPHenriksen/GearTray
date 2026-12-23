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
    private readonly CheckBox _autoBackup = new() { Text = "Make a copy of all settings by itself", AutoSize = true };
    private readonly ComboBox _copies = Ui.Combo<string?>();
    private readonly Label _folder = new() { AutoSize = true, MaximumSize = new Size(300, 0), Margin = new Padding(3, 8, 6, 3) };
    private readonly Button _restore, _noFolder;
    private readonly Label _updateState = new() { AutoSize = true, MaximumSize = new Size(580, 0) };
    private readonly CheckBox _updateCheck = new() { Text = "Look for a newer .NET once a day, and tell me", AutoSize = true };

    private readonly CheckBox _firmwareCheck = new() { Text = "Look for newer firmware once a week, and tell me", AutoSize = true };
    private readonly Label _bios = FirmwareLabel(), _mouseFirmware = FirmwareLabel(), _controllerFirmware = FirmwareLabel(), _keyboardFirmware = FirmwareLabel(), _firmwareState = new() { AutoSize = true, MaximumSize = new Size(580, 0) };
    private readonly Button _biosPage, _mousePage;
    private static Label Said(string text) { var l = FirmwareLabel(); l.Text = text; return l; }
    private static Label FirmwareLabel() => new() { AutoSize = true, MaximumSize = new Size(300, 0), Margin = new Padding(3, 8, 6, 3) };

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

        var backup = AddSection("settingsfile", "Backup");
        backup.Span(_autoBackup);
        _copies.Width = 260;
        backup.Row("Copies", Section.Line(_copies, _restore = Ui.Button("Put back…", async (_, _) => await Alone(RestoreCopy)),
            Ui.Button("Back up now", async (_, _) => await Alone(BackUpNow))));
        backup.Row("Also copy to", Section.Line(_folder, Ui.Button("Choose…", async (_, _) => await ChooseFolder()),
            _noFolder = Ui.Button("Stop", async (_, _) => { await Tray.SetBackupFolderAsync(""); ShowBackups(); Status("Copies are only kept in GearTray's own folder now."); })));
        backup.Row("As a file", Section.Line(
            Ui.Button("Export settings…", async (_, _) => await Alone(ExportSettings)),
            Ui.Button("Import settings…", async (_, _) => await Alone(ImportSettings))));
        backup.Note("A copy has all of GearTray's settings, and what the mouse (all five profiles) and the headset keep themselves: DPI, buttons, EQ and so on. " +
                    $"One is made shortly after you change something. The last {Backups.Keep} are kept, among them one for each of the last {Backups.KeepDays} days with a change. A second folder, on another drive or in the " +
                    "cloud, survives this drive failing. Other programs can read what's there: text in macros and your weather place too. “Back up now”, " +
                    "Export and Put back switch the mouse through its five profiles for a moment.");
        _autoBackup.Checked = Tray.Settings.Backup.Automatic;
        _autoBackup.CheckedChanged += (_, _) => { Tray.Settings.Backup.Automatic = _autoBackup.Checked; Tray.SaveSettings(); };

        var updates = AddSection("updates", "Updates");
        updates.Span(_updateState);
        updates.Span(_updateCheck);
        updates.Span(Section.Line(
            Ui.Button("Check now", async (_, _) => await CheckNow()),
            Ui.Button("Update…", (_, _) => StartUpdate())));
        updates.Note("GearTray.exe carries .NET inside it, so Windows Update doesn't keep that part up to date. Update builds GearTray again with the " +
                     "newest .NET from Microsoft, on this PC, in the folder it was built in. It compares the source with GitHub first, checks the " +
                     "download, runs GearTray's own checks and a Microsoft Defender scan, and then asks for admin rights once. If the new one " +
                     "doesn't start, the old one comes back. The daily check reads Microsoft's public release list and sends nothing about you.");
        _updateCheck.Checked = Tray.Settings.Updates.Check;
        _updateCheck.CheckedChanged += (_, _) => { Tray.Settings.Updates.Check = _updateCheck.Checked; Tray.SaveSettings(); };

        var firmware = AddSection("firmware", "Firmware");
        firmware.Row("Motherboard", Section.Line(_bios, _biosPage = Ui.Button("ASUS's page…", (_, _) => OpenPage(FirmwareCheck.Page(FirmwareCheck.Motherboard()!.Value.Board)))));
        firmware.Row("Mouse", Section.Line(_mouseFirmware, _mousePage = Ui.Button("ASUS's page…", (_, _) => OpenPage(FirmwareCheck.Page(FirmwareCheck.Listed(MouseShown)!)))));
        firmware.Row("Controller", Section.Line(_controllerFirmware, Ui.Button("How to update…", (_, _) => OpenPage(FirmwareCheck.ControllerPage))));
        firmware.Row("Keyboard", Section.Line(_keyboardFirmware, Ui.Button("Razer's page…", (_, _) => OpenPage(FirmwareCheck.KeyboardPage))));
        firmware.Row("Headset", Section.Line(Said(FirmwareCheck.HeadsetText), Ui.Button("SteelSeries GG…", (_, _) => OpenPage(FirmwareCheck.HeadsetPage))));
        firmware.Row("Tablet", Section.Line(Said(FirmwareCheck.TabletText), Ui.Button("Wacom's page…", (_, _) => OpenPage(FirmwareCheck.TabletPage))));
        firmware.Span(_firmwareState);
        firmware.Span(_firmwareCheck);
        firmware.Span(Ui.Button("Check now", async (_, _) => await CheckFirmwareNow()));
        firmware.Note("GearTray only tells you: updating is done with the maker's own program, or in the BIOS. To look, it asks ASUS's support site for the names of " +
                      "your motherboard and mouse, and sends nothing else. Where it can't check, because the maker publishes nothing a program could compare, it " +
                      "reminds you twice a year to look yourself. An update can go wrong, so do one for a problem you have or for security, not just because it's newer.");
        _firmwareCheck.Checked = Tray.Settings.Firmware.Check;
        _firmwareCheck.CheckedChanged += (_, _) => { Tray.Settings.Firmware.Check = _firmwareCheck.Checked; Tray.SaveSettings(); };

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

    protected override Task LoadAsync()
    {
        ShowBackups();
        ShowUpdates();
        ShowFirmware();
        return Task.CompletedTask;
    }

    public override void Activated()
    {
        ShowBackups();
        ShowUpdates();
        ShowFirmware();
    }

    private static string Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    // ---------- backup ----------

    private bool _busy;

    /// <summary>One backup action at a time: a second click while the devices are read would open a second question.</summary>
    private async Task Alone(Func<Task> action)
    {
        if (_busy) { Status("Still busy with the last one…"); return; }
        _busy = true;
        try { await action(); }
        finally { _busy = false; }
    }

    private void ShowBackups()
    {
        if (_copies.IsDisposed) return;
        string? chosen = Ui.Value<string?>(_copies);
        _copies.Items.Clear();
        try { foreach (var (path, made) in Tray.Backups.List()) _copies.Items.Add(new Item<string?>(Day(made), path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Backups: " + ex.Message); }
        if (_copies.Items.Count == 0) _copies.Items.Add(new Item<string?>("none yet", null));
        Ui.Select(_copies, chosen);
        if (_copies.SelectedIndex < 0) _copies.SelectedIndex = 0;
        _restore.Enabled = Ui.Value<string?>(_copies) is not null;
        var b = Tray.Settings.Backup;
        _folder.Text = b.Folder.Length == 0 ? "no second folder" : b.Folder + (Tray.BackupProblem is { } why ? $"\nThe newest copy isn't there: {why}" : "");
        _noFolder.Enabled = b.Folder.Length > 0;
    }

    private static string Day(DateTime made) => made.Date == DateTime.Today ? $"today, {made:HH:mm}"
        : made.Date == DateTime.Today.AddDays(-1) ? $"yesterday, {made:HH:mm}" : $"{made:d MMMM yyyy, HH:mm}";

    private async Task BackUpNow()
    {
        Status("Reading the mouse and headset…");
        try
        {
            Tray.SaveSettingsIfPending();
            var (made, problems) = await Tray.BackUpAsync(allProfiles: true);
            if (_copies.IsDisposed) return;
            ShowBackups();
            Status((made is null ? "Nothing has changed since the newest copy." : "Backup made.")
                   + (problems.Count > 0 ? $" Not read now, so as last known: {string.Join("; ", problems)}." : "")
                   + (Tray.BackupProblem is { } why ? $" The second folder: {why}" : ""));
        }
        catch (Exception ex) { Log.Error("Backup", ex); Status("The backup couldn't be made: " + ex.Message); }
    }

    private async Task ChooseFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "Where should copies of the backups go?", UseDescriptionForTitle = true, ShowNewFolderButton = true };
        if (Tray.Settings.Backup.Folder is { Length: > 0 } now && Directory.Exists(now)) dlg.InitialDirectory = now;
        if (dlg.ShowDialog(Page.FindForm()) != DialogResult.OK) return;
        Status("Copying the newest backup there…");
        await Tray.SetBackupFolderAsync(dlg.SelectedPath);
        if (_copies.IsDisposed) return;
        ShowBackups();
        Status(Tray.BackupProblem is { } why ? $"That folder can't be used: {why}" : $"Copies also go to {dlg.SelectedPath} from now on.");
    }

    private async Task RestoreCopy()
    {
        if (Ui.Value<string?>(_copies) is not { } path) return;
        await PutBack(path, $"the backup of {_copies.Text}");
    }

    /// <summary>Everything into a file the user picks.</summary>
    private async Task ExportSettings()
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
        Status("Reading the mouse and headset…");
        try
        {
            var problems = await Tray.ExportAsync(dlg.FileName);
            Log.Info($"Settings exported to {dlg.FileName}");
            Status($"Settings exported to {dlg.FileName}" + (problems.Count > 0 ? $". Not read now, so as last known: {string.Join("; ", problems)}." : ""));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Settings export: " + ex.Message);
            Status("The settings couldn't be exported: " + ex.Message);
        }
    }

    /// <summary>Settings from a file the user picks.</summary>
    private async Task ImportSettings()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Import GearTray's settings",
            Filter = "GearTray settings (*.json)|*.json|All files (*.*)|*.*",
            InitialDirectory = Documents,
        };
        if (dlg.ShowDialog(Page.FindForm()) != DialogResult.OK) return;
        await PutBack(dlg.FileName, Path.GetFileName(dlg.FileName));
    }

    /// <summary>
    /// A backup or a settings file: shows what would change, then puts back what's ticked. The devices first, since taking
    /// GearTray's own settings restarts it.
    /// </summary>
    private async Task PutBack(string path, string name)
    {
        AppSettings settings;
        Devices.DeviceBackup? saved;
        List<SettingFix> fixes;
        try { (settings, saved, fixes) = Backups.Read(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            string why = ex is System.Text.Json.JsonException ? "It isn't a GearTray settings file." : ex.Message;
            Log.Warn($"Settings from {path}: {ex.Message}");
            MessageBox.Show(Page.FindForm(), $"Nothing was put back from {name}. {why}", "Put settings back", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        foreach (var fix in fixes) Log.Warn($"Settings from {path}: {fix}");

        Tray.KeepNow(settings);
        DevicePart? mouse = null, headset = null;
        if (saved is not null)
        {
            Status("Reading the mouse and headset…");
            var problems = new List<string>();
            var now = await Tray.ReadDevicesAsync(allProfiles: true, problems);
            if (_copies.IsDisposed) return;
            string Why(string what) => problems.FirstOrDefault(p => p.Contains(what) || p.Contains("program profile")) ?? "it can't be read now";
            if (saved.Mouse is { Profiles.Count: > 0 } m)
                mouse = new($"Mouse ({m.Model}), {(m.Profiles.Count == 1 ? "1 profile" : $"{m.Profiles.Count} profiles")}",
                    now.Mouse is null || now.Mouse.Model != m.Model ? [] : Devices.MouseBackup.Changes(now.Mouse, m),
                    now.Mouse is null ? Why("mouse") : now.Mouse.Model != m.Model ? $"another mouse is connected ({now.Mouse.Model})" : null);
            if (saved.Headset is { } h)
                headset = new("Headset and base station", now.Headset is null ? [] : Devices.HeadsetBackup.Changes(now.Headset, h), now.Headset is null ? Why("base station") : null);
            Status("");
        }

        using var ask = new ImportForm(name, settings, fixes, Backups.Changes(Tray.Settings, settings), mouse, headset);
        if (ask.ShowDialog(Page.FindForm()) != DialogResult.OK) return;
        if (ask.TakeMouse || ask.TakeHeadset)
        {
            Status("Putting the devices' settings back…");
            var report = await Tray.RestoreDevicesAsync(ask.TakeMouse ? saved!.Mouse : null, ask.TakeHeadset ? saved!.Headset : null, ask.TakeSettings ? settings : Tray.Settings);
            // The window can have been closed meanwhile (or made anew in the other look): what was chosen is finished all the same.
            bool open = !_copies.IsDisposed;
            if (open)
            {
                await Form.Reload();
                Status(report.Count == 0 ? "Put back." : "Not everything was put back.");
            }
            if (report.Count > 0)
                MessageBox.Show(open ? Page.FindForm() : null, "Not everything was put back:\n\n" + string.Join("\n", report.Take(20)), "Put settings back", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        if (ask.TakeSettings) await Tray.RestartWithBackupAsync(settings);
    }

    // ---------- updates ----------

    private void ShowUpdates()
    {
        if (_updateState.IsDisposed) return;
        var u = Tray.Settings.Updates;
        string inside = $".NET inside GearTray: {DotnetUpdate.Inside}";
        _updateState.Text = u.Newest.Length == 0 ? $"{inside}. The newest: not checked yet."
            : (Tray.UpdateWaiting ? $"{inside}. Microsoft has {u.Newest}{(u.Security ? ", which fixes security holes" : "")}: press Update." : $"{inside}, the newest.")
              + $" Checked {(u.LastChecked is { } at ? Day(at) : "never")}."
              + (u.SupportEnds is { } end ? $" Microsoft supports this line until {end:d MMMM yyyy}." : "");
        if (Tray.UpdateProblem is { } why) _updateState.Text += $"\nThe last check didn't work: {why}";
    }

    private async Task CheckNow()
    {
        Status("Asking Microsoft…");
        await Tray.AskForUpdateAsync();
        ShowUpdates();
        Status(Tray.UpdateProblem is { } why ? "The check didn't work: " + why : Tray.UpdateWaiting ? "There's a newer .NET: press Update." : "GearTray has the newest .NET.");
    }

    private void StartUpdate()
    {
        string question = (Tray.UpdateWaiting || Tray.Settings.Updates.Newest.Length == 0 ? "" : "GearTray has the newest .NET already, so this only builds the same again.\n\n")
            + "Update GearTray now? A window shows each step. It downloads up to 400 MB, takes a few minutes, and Windows asks for admin rights before anything is replaced. " +
              "GearTray keeps running until then.";
        if (MessageBox.Show(Page.FindForm(), question, "Update GearTray", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        Status(TrayContext.StartUpdate() ?? "The update runs in its own window.");
    }

    // ---------- firmware ----------

    private string? MouseShown => Tray.MouseName ?? (Tray.Settings.Firmware.Mouse.Of is { Length: > 0 } seen ? seen : null);

    private void ShowFirmware()
    {
        if (_bios.IsDisposed) return;
        var f = Tray.Settings.Firmware;
        var board = FirmwareCheck.Motherboard();
        _bios.Text = FirmwareCheck.BiosText(board, f.Motherboard);
        _biosPage.Visible = board is not null;
        _mouseFirmware.Text = FirmwareCheck.MouseText(MouseShown, f.Mouse);
        _mousePage.Visible = FirmwareCheck.Listed(MouseShown) is not null;
        _controllerFirmware.Text = FirmwareCheck.ControllerText(f.Controller);
        _keyboardFirmware.Text = FirmwareCheck.KeyboardText(Tray.Devices.Get<Devices.RazerHuntsmanElite>()?.Firmware);
        _firmwareState.Text = (f.LastChecked is { } at ? $"Checked {Day(at)}." : "Not checked yet.") + (Tray.FirmwareProblem is { } why ? $" The last check didn't work: {why}" : "");
    }

    private async Task CheckFirmwareNow()
    {
        Status("Asking ASUS…");
        await Tray.AskForFirmwareAsync();
        ShowFirmware();
        Status(Tray.FirmwareProblem is { } why ? "Not everything could be checked: " + why : "Checked.");
    }

    private void OpenPage(string url)
    {
        try { ShellOpen.Open(url); }
        catch (Exception ex) { Log.Warn($"Couldn't open {url}: {ex.Message}"); Status("The page couldn't be opened: " + ex.Message); }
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
