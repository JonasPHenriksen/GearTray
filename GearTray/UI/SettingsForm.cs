using GearTray.UI.Tabs;
using GearTray.Util;

namespace GearTray.UI;

/// <summary>
/// Settings window: one tab per device plus Programs and General. Every block can be hidden ("hide" link or the
/// General tab's list); hidden tabs are removed from the window.
/// </summary>
public sealed class SettingsForm : Form
{
    private readonly TrayContext _tray;
    private readonly TabControl _tabs = new ThemedTabControl { Dock = DockStyle.Fill };
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 10, 0) };
    private readonly CheckBox _dark = new() { Text = "Dark mode", AutoSize = true, Dock = DockStyle.Right, Padding = new Padding(0, 0, 10, 0) };
    private readonly List<SettingsTab> _all;
    private readonly GeneralTab _general;
    private SettingsTab? _active;
    private bool _loading;

    /// <param name="tabKey">The tab to open on (the window is rebuilt on it when the look changes).</param>
    internal SettingsForm(TrayContext tray, string? tabKey = null)
    {
        _tray = tray;
        Text = "GearTray";
        Font = SystemFonts.MessageBoxFont ?? Font;
        AutoScaleMode = AutoScaleMode.Font;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(720, 780);
        MinimumSize = new Size(620, 520);
        Icon = Logo.CreateIcon();

        _general = new GeneralTab(this, tray);
        _all =
        [
            new MouseTab(this, tray),
            new KeyboardTab(this, tray),
            new HeadsetTab(this, tray),
            new ControllerTab(this, tray),
            new TabletTab(this, tray),
            new ProgramsTab(this, tray),
            new PcTab(this, tray),
            new InsightsTab(this, tray),
            _general,
        ];
        // Bottom bar: the status line, and the Dark mode switch on the right, where Wabbajack Wizard has it.
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 30 };
        bottom.Controls.Add(_status);
        bottom.Controls.Add(_dark);
        _dark.Checked = Theme.Dark;
        _dark.CheckedChanged += (_, _) => _tray.SetDarkMode(_dark.Checked);
        Controls.Add(_tabs);
        Controls.Add(bottom);
        ApplyVisibility();
        _general.FillVisibility(_all);
        if (tabKey is not null) SelectTab(tabKey.Split('.')[0]);

        _tabs.SelectedIndexChanged += (_, _) => SwitchTab();
        Shown += async (_, _) => { await ReloadAll(); SwitchTab(); if (tabKey?.Contains('.') == true) SelectTab(tabKey); };
        FormClosing += (_, _) => _active?.Deactivated();
        FormClosed += (_, _) =>
        {
            // The tray outlives this window: let go of its events, so the closed window can be freed.
            foreach (var tab in _all)
            {
                try { tab.Closed(); }
                catch (Exception ex) { Log.Error($"Closing the {tab.Title} tab", ex); }
            }
            // Hidden tabs aren't part of the window, so closing it doesn't dispose them.
            foreach (var tab in _all)
                if (!_tabs.TabPages.Contains(tab.Page)) tab.Page.Dispose();
            _tray.SaveSettingsIfPending(); // a change still waiting (a slider just moved) is written now
        };
    }

    /// <summary>The key of the tab on show.</summary>
    public string? SelectedTabKey => _all.FirstOrDefault(t => t.Page == _tabs.SelectedTab)?.Key;

    /// <summary>Show a tab by its key ("pc"), or one of its blocks ("pc.startup"), if they're shown at all.</summary>
    public void SelectTab(string key)
    {
        string tabKey = key.Split('.')[0];
        if (_all.FirstOrDefault(t => t.Key == tabKey) is not { } tab) return;
        var section = tab.Sections.FirstOrDefault(s => s.Id == key);
        if (!_tabs.TabPages.Contains(tab.Page) || (section is not null && _tray.Settings.IsHidden(section.Id)))
        {
            Status($"“{section?.Title ?? tab.Title}” is hidden. The General tab lists it, to show it again.");
            return;
        }
        _tabs.SelectedTab = tab.Page;
        if (section?.Parent is ScrollableControl body) body.AutoScrollPosition = new Point(0, section.Top - body.AutoScrollPosition.Y);
    }

    protected override void OnLoad(EventArgs e)
    {
        Theme.Apply(this);
        base.OnLoad(e);
    }

    private void SwitchTab()
    {
        var next = _all.FirstOrDefault(t => t.Page == _tabs.SelectedTab);
        if (next == _active) return;
        _active?.Deactivated();
        _active = next;
        _active?.Activated();
    }

    // ---------- visibility ----------

    internal void HideSection(Section s)
    {
        SetVisible(s.Id, false);
        Status($"Hid “{s.Title}”. The General tab lists it, to show it again.");
    }

    internal void SetVisible(string id, bool visible)
    {
        var hidden = _tray.Settings.HiddenSections;
        hidden.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (!visible) hidden.Add(id);
        _tray.SaveSettings();
        ApplyVisibility();
        _general.FillVisibility(_all);
    }

    internal void ShowEverything()
    {
        _tray.Settings.HiddenSections.Clear();
        _tray.SaveSettings();
        ApplyVisibility();
        _general.FillVisibility(_all);
        Status("Everything is shown again.");
    }

    private void ApplyVisibility()
    {
        var selected = _tabs.SelectedTab;
        _tabs.SuspendLayout();
        _tabs.TabPages.Clear();
        foreach (var tab in _all)
        {
            foreach (var s in tab.Sections) s.Visible = !_tray.Settings.IsHidden(s.Id);
            if (tab == _general || !_tray.Settings.IsHidden($"tab.{tab.Key}")) _tabs.TabPages.Add(tab.Page);
        }
        if (selected is not null && _tabs.TabPages.Contains(selected)) _tabs.SelectedTab = selected;
        _tabs.ResumeLayout();
    }

    // ---------- loading, status, device I/O ----------

    /// <summary>Called by the tray when devices connect/disconnect or another part of the app changed them.</summary>
    public async void OnDevicesChanged()
    {
        if (!_loading && Visible) await ReloadAll(keepEdits: true);
    }

    /// <summary>Every tab as the devices and settings are now, for a tab that changed them itself.</summary>
    internal Task Reload() => ReloadAll(keepEdits: true);

    /// <summary>Screens came, went or changed: the PC tab lists them.</summary>
    public async void OnScreensChanged()
    {
        if (_loading || !Visible || _active is not PcTab pc) return;
        try { await pc.Load(); }
        catch (Exception ex) { Log.Error("Loading the PC tab", ex); }
    }

    /// <summary>HDR in games: another game on the list, an answer from a store, or a game that started.</summary>
    public async void OnHdrChanged()
    {
        if (_loading || !Visible || _active is not PcTab pc) return;
        try { await pc.LoadHdr(); }
        catch (Exception ex) { Log.Error("Loading HDR in games", ex); }
    }

    /// <param name="keepEdits">Leave tabs with changes that aren't applied yet as they are.</param>
    private async Task ReloadAll(bool keepEdits = false)
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var kept = new List<string>();
            foreach (var tab in _all)
            {
                if (keepEdits && tab.Edited) { kept.Add(tab.Title); continue; }
                try { await tab.Load(); }
                catch (Exception ex) { Log.Error($"Loading the {tab.Title} tab", ex); }
            }
            if (kept.Count > 0) Status($"A device or setting changed. Your changes under {string.Join(" and ", kept)} aren't applied yet and still there.");
            else Status(Elevation.IsAdmin ? "Ready." : "Ready. Running without admin rights: no keyboard lighting, FPS, CPU temperature or disk health (see General).");
        }
        finally { _loading = false; }
    }

    internal void Status(string text) => _status.Text = text;

    internal async Task<bool> Run(string message, Action action)
    {
        Status(message);
        UseWaitCursor = true;
        try
        {
            await _tray.Devices.RunAsync(action);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(message, ex);
            Status("Didn't work: " + ex.Message);
            return false;
        }
        finally { UseWaitCursor = false; }
    }

    /// <summary>Diagnostics (--screenshot): render every tab's full content to a PNG after the devices were read.</summary>
    public async Task CaptureTabsAsync(string dir)
    {
        await _tray.Started;
        await ReloadAll();
        ClientSize = new Size(ClientSize.Width, 2600); // tall enough that nothing scrolls (the window is off-screen)
        foreach (var tab in _all)
        {
            if (!_tabs.TabPages.Contains(tab.Page)) continue;
            _tabs.SelectedTab = tab.Page;
            await Task.Delay(500);
            var body = tab.Page.Controls.OfType<FlowLayoutPanel>().First(p => p.Dock == DockStyle.Fill);
            int h = body.Controls.Cast<Control>().Where(c => c.Visible).Select(c => c.Bottom).DefaultIfEmpty(100).Max() + 10;
            using var bmp = new Bitmap(body.Width, Math.Min(h, body.Height));
            body.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
            bmp.Save(Path.Combine(dir, $"tab-{tab.Key}.png"), System.Drawing.Imaging.ImageFormat.Png);
            // Each section on its own too: a long tab can be taller than the window may get.
            foreach (var section in tab.Sections.Where(s => s.Visible && s.Width > 0 && s.Height > 0))
            {
                using var part = new Bitmap(section.Width, section.Height);
                section.DrawToBitmap(part, new Rectangle(0, 0, part.Width, part.Height));
                part.Save(Path.Combine(dir, $"section-{section.Id}.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            if (tab is InsightsTab insights) await insights.CaptureChartsAsync(dir);
        }
        // The macro editor, filled in as the screen key for screen 3 on Pause.
        var sample = new Input.Macro { Name = "Screen 3", TriggerVk = 0x13, Screen = 3 };
        using var dlg = new MacroEditorForm(_tray, sample) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
        dlg.Show();
        await Task.Delay(500);
        using (var shot = new Bitmap(dlg.Width, dlg.Height))
        {
            dlg.DrawToBitmap(shot, new Rectangle(0, 0, shot.Width, shot.Height));
            shot.Save(Path.Combine(dir, "dialog-macro.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        dlg.Close();
        // What Import settings asks, for a file with a macro, a remap and a value that can't be used.
        var file = new AppSettings();
        file.KeyboardFeatures.Macros.Add(new Input.Macro { Name = "Greeting", TriggerVk = 0x7B, Ctrl = true, Text = "Hello, and thanks for the message.\nI'll look at it tonight." });
        file.KeyboardFeatures.Remaps.Add(new Input.KeyRemap(0x14, 0xA2));
        using var ask = new ImportForm("GearTray settings 2026-12-22.json", file, [new SettingFix("LowBatteryPercent", "can't be 900 (it goes from 5 to 50)", "now 50")],
                ["LowBatteryPercent: 15 → 50", "Tablet.LeftHanded: false → true"],
                new("Mouse (ROG Harpe Ace Aim Lab Edition), 5 profiles", ["Profile 1: DPI: 800, 1600, 3200, 6400 → 400, 800, 1600, 3200", "Profile 1: Forward (side): Forward → Key F13 (use as a macro trigger)"]),
                new("Headset and base station", [], "the base station isn't connected"))
            { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
        ask.Show();
        await Task.Delay(300);
        using (var shot = new Bitmap(ask.Width, ask.Height))
        {
            ask.DrawToBitmap(shot, new Rectangle(0, 0, shot.Width, shot.Height));
            shot.Save(Path.Combine(dir, "dialog-import.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        ask.Close();
    }
}
