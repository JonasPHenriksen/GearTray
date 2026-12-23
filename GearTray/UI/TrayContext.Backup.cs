using GearTray.Devices;
using GearTray.Util;

namespace GearTray.UI;

/// <summary>The tray's part in backups: when a copy is made, reading the devices for it, and putting them back.</summary>
public sealed partial class TrayContext
{
    private readonly Backups _backups = new(Path.Combine(Log.Directory, "backups"));
    internal Backups Backups => _backups;

    /// <summary>What the devices keep, as last read (at first: from the newest copy).</summary>
    private DeviceBackup KnownDevices => _knownDevices ??= ReadKnownDevices();
    private DeviceBackup? _knownDevices;

    private long? _backupDueAt;   // something was set: when to make a copy (Environment.TickCount64)
    private DateTime _backedUpAt; // the last look at whether a copy is needed
    private bool _backingUp;
    private int _backupTries;     // since a reading for a changed setting last worked
    // The mouse couldn't go back to its own profile after a reading or a restore (it fell asleep): which one that is, and
    // whether to save that too. Done when it next answers.
    private int? _mouseHome;
    private bool _mouseHomeSaves;

    /// <summary>Why the second folder doesn't have the newest copy, or null.</summary>
    public string? BackupProblem { get; private set; }

    private DeviceBackup ReadKnownDevices()
    {
        try { return _backups.List() is [var newest, ..] ? Backups.Read(newest.Path).Devices ?? new() : new(); }
        catch (Exception ex) { Log.Warn("Backup: the newest copy can't be read: " + ex.Message); return new(); }
    }

    /// <summary>Something was set: a copy is made once it has been quiet for half a minute.</summary>
    public void BackupSoon() => _backupDueAt = Environment.TickCount64 + 30_000;

    /// <summary>
    /// Every minute: a copy after a change, and once a day (a setting can also be changed on the device, or by another
    /// program). Not while a game runs or a program profile has the devices on other settings.
    /// </summary>
    private async void KeepBackup()
    {
        if (PreviewOnly || _exiting || _backingUp || !Settings.Backup.Automatic || _games.RunningGame() is not null || DevicesOnLoan) return;
        bool due = _backupDueAt is long at && Environment.TickCount64 >= at;
        // The mouse sleeps most of the time nobody moves it, so its first reading can have to wait.
        bool mouseMissing = AllProfilesMissing && !_mouseAsleep && _mouseBattery is not null && Devices.Get<RogOmniMouse>() is { Connected: true, CanWriteSettings: true };
        var since = DateTime.Now - _backedUpAt;
        if (!due && since < TimeSpan.FromDays(1) && !(mouseMissing && since > TimeSpan.FromHours(1))) return;
        try
        {
            var (_, problems) = await BackUpAsync(allProfiles: AllProfilesMissing);
            // Most often the mouse is asleep: what was set on it isn't in a copy yet. Tried again for an hour.
            if (due && problems.Count > 0 && ++_backupTries < 6) _backupDueAt ??= Environment.TickCount64 + 600_000;
            else _backupTries = 0;
        }
        catch (Exception ex) { Log.Error("Backup", ex); }
    }

    private bool AllProfilesMissing => KnownDevices.Mouse is not { Profiles.Count: >= 5 };

    /// <summary>A program profile or the burn-in test has put other settings on the mouse or headset for now.</summary>
    private bool DevicesOnLoan => ActiveProfile is not null || _mouseProfileBefore is not null || _eqBefore is not null || _brightnessBeforeTest is not null;
    private const string OnLoan = "a program profile or the burn-in test has changed the mouse or headset for now";

    /// <summary>Makes a copy if anything was set since the last, and brings the second folder up to date.</summary>
    /// <returns>The new copy (null: the newest one still says it all) and what couldn't be read.</returns>
    internal async Task<(string? Made, List<string> Problems)> BackUpAsync(bool allProfiles)
    {
        var problems = new List<string>();
        if (_backingUp) throw new InvalidOperationException("one is being made already");
        _backingUp = true;
        try
        {
            _backupDueAt = null;
            _backedUpAt = DateTime.Now;
            Remember(await ReadDevicesAsync(allProfiles, problems));
            string? made = _backups.Save(Settings, KnownDevices, DateTime.Now);
            if (made is not null) Log.Info($"Backup made: {Path.GetFileName(made)}{(problems.Count > 0 ? $" ({string.Join("; ", problems)}: as last read)" : "")}");
            await CopyBackupAsync();
            return (made, problems);
        }
        finally { _backingUp = false; }
    }

    /// <summary>
    /// The settings window has written to a device: what it keeps now is noted right away, while the mouse is awake and on
    /// the profile that was changed. The copy itself follows (BackupSoon).
    /// </summary>
    public async void DeviceChanged()
    {
        BackupSoon();
        try { Remember(await ReadDevicesAsync(allProfiles: false, [])); }
        catch (Exception ex) { Log.Warn("Backup: reading a changed device: " + ex.Message); }
    }

    private void Remember(DeviceBackup read) => _knownDevices = new DeviceBackup
    {
        Mouse = read.Mouse?.Over(KnownDevices.Mouse) ?? KnownDevices.Mouse,
        Headset = read.Headset ?? KnownDevices.Headset,
    };

    /// <summary>What the mouse and the headset keep right now; null for one that can't be read, with the reason in problems.</summary>
    internal async Task<DeviceBackup> ReadDevicesAsync(bool allProfiles, List<string> problems)
    {
        if (DevicesOnLoan) { problems.Add(OnLoan); return new(); }
        var mouse = Devices.Get<RogOmniMouse>();
        var headset = Devices.Get<ArctisNovaProWireless>();
        // With the battery light the wheel is GearTray's, whatever else is on; "lights off" replaces the light it noted.
        var light = Settings.MouseBatteryLight.Enabled ? new MouseLight(true, null)
            : Settings is { LightsOff: true, MouseLightingBeforeOff: { } own } ? new MouseLight(true, own) : default;
        var before = KnownDevices.Headset;
        return await Devices.RunAsync(() =>
        {
            var read = new DeviceBackup();
            if (mouse is not { Connected: true, CanWriteSettings: true }) problems.Add("the mouse isn't connected");
            else
                try
                {
                    int home = _mouseHome ?? mouse.GetProfile();
                    if (allProfiles) _mouseHome = home;
                    read.Mouse = MouseBackup.Read(mouse, allProfiles, light, _mouseHome);
                    (_mouseHome, _mouseHomeSaves) = (null, false);
                }
                catch (Exception ex) { problems.Add(ex is MouseAsleepException ? "the mouse is asleep" : "the mouse: " + ex.Message); }
            if (headset is not { Connected: true }) problems.Add("the base station isn't connected");
            else
                try { read.Headset = HeadsetBackup.Read(headset, before); }
                catch (Exception ex) { problems.Add("the base station: " + ex.Message); }
            return read;
        });
    }

    /// <summary>
    /// Puts the mouse and the headset back as a backup has them, then reads them again.
    /// </summary>
    /// <param name="settings">GearTray's settings that will be in force: with its battery light on, the wheel's light is GearTray's.</param>
    /// <returns>What isn't as the backup says, a line each; empty when everything is.</returns>
    internal async Task<List<string>> RestoreDevicesAsync(MouseBackup? mouseBackup, HeadsetBackup? headsetBackup, AppSettings settings)
    {
        if (DevicesOnLoan) return [$"Nothing yet: {OnLoan}. Try again when that has ended."];
        var report = new List<string>();
        var mouse = Devices.Get<RogOmniMouse>();
        var headset = Devices.Get<ArctisNovaProWireless>();
        bool keepLight = settings.MouseBatteryLight.Enabled || Settings.LightsOff;
        var known = KnownDevices.Headset?.CustomEq;
        var read = new DeviceBackup();
        await Devices.RunAsync(() =>
        {
            if (mouseBackup is not null)
                try
                {
                    if (mouse is not { Connected: true, CanWriteSettings: true }) throw new InvalidOperationException("it isn't connected");
                    Log.Info("Backup: putting the mouse's settings back");
                    var skipped = new List<string>();
                    (_mouseHome, _mouseHomeSaves) = (_mouseHome ?? mouse.GetProfile(), true);
                    mouseBackup.Restore(mouse, keepLight, skipped, _mouseHome);
                    report.AddRange(skipped.Select(s => "Mouse: " + s));
                    read.Mouse = MouseBackup.Read(mouse, all: true, new(keepLight, null), _mouseHome);
                    (_mouseHome, _mouseHomeSaves) = (null, false);
                    report.AddRange(MouseBackup.Changes(read.Mouse, mouseBackup).Select(c => $"Mouse: this didn't change: {c}"));
                }
                catch (Exception ex) { Log.Error("Backup: the mouse", ex); report.Add($"Mouse: not all of it was put back: {ex.Message}"); }
            if (headsetBackup is not null)
                try
                {
                    if (headset is not { Connected: true }) throw new InvalidOperationException("the base station isn't connected");
                    Log.Info("Backup: putting the headset's settings back");
                    headsetBackup.Restore(headset, known);
                    read.Headset = HeadsetBackup.Read(headset, headsetBackup);
                    report.AddRange(HeadsetBackup.Changes(read.Headset, headsetBackup).Select(c => $"Headset: this didn't change: {c}"));
                }
                catch (Exception ex) { Log.Error("Backup: the headset", ex); report.Add($"Headset: not all of it was put back: {ex.Message}"); }
        });
        Remember(read); // or the next copy would have the other profiles as they were before
        foreach (string line in report) Log.Warn("Backup: " + line);
        BackupSoon();
        RefreshStatus();
        return report;
    }

    /// <summary>The mouse answers again: back to its own profile, if a reading or a restore had to leave it on another.</summary>
    private async void BringMouseHome()
    {
        if (_mouseHome is not int home || DevicesOnLoan || Devices.Get<RogOmniMouse>() is not { Connected: true } mouse) return;
        try
        {
            await Devices.RunAsync(() =>
            {
                if (_mouseHome != home) return; // a reading meanwhile did it
                if (_mouseHomeSaves) mouse.SwitchProfileAndSave(home); else mouse.SwitchProfile(home);
                if (mouse.GetProfile() == home) (_mouseHome, _mouseHomeSaves) = (null, false);
            });
            if (_mouseHome is null) Log.Info($"Mouse: back on its own profile {home}");
        }
        catch (Exception ex) { Log.Warn($"Mouse: going back to profile {home}: {ex.Message} Trying again when it answers."); }
    }

    /// <summary>
    /// GearTray's own settings from a backup, by a restart. What belongs to this moment and not to the file stays: whether
    /// the lights are off (the devices are that way now), and the second folder if the file knows none.
    /// </summary>
    internal async Task RestartWithBackupAsync(AppSettings settings)
    {
        KeepNow(settings);
        // With the battery light the wheel's own light is off, stored in the mouse, as the Mouse tab sets it.
        if (settings.MouseBatteryLight.Enabled && !Settings.MouseBatteryLight.Enabled && Devices.Get<RogOmniMouse>() is { Connected: true, HasLighting: true } mouse)
            try { await Devices.RunAsync(() => mouse.ApplyLighting(new MouseLighting(MouseLightMode.Off, Color.Black, 0), persist: true)); }
            catch (Exception ex) { Log.Warn("Backup: the wheel's own light stays on until it's switched off on the Mouse tab: " + ex.Message); }
        RestartWithSettings(settings);
    }

    /// <summary>See RestartWithBackupAsync; also for showing what would change.</summary>
    internal void KeepNow(AppSettings settings)
    {
        (settings.LightsOff, settings.MouseLightingBeforeOff, settings.KeyboardTurnedDown) = (Settings.LightsOff, Settings.MouseLightingBeforeOff, Settings.KeyboardTurnedDown);
        if (settings.Backup.Folder.Length == 0) settings.Backup.Folder = Settings.Backup.Folder;
    }

    /// <summary>Everything into a file the user picked.</summary>
    /// <returns>What couldn't be read from the devices, and is in the file as last read.</returns>
    internal async Task<List<string>> ExportAsync(string path)
    {
        SaveSettingsIfPending(); // a change still waiting goes into the file too
        var problems = new List<string>();
        Remember(await ReadDevicesAsync(allProfiles: true, problems));
        SafeFile.Write(path, Backups.Compose(Settings, KnownDevices), durable: true, shared: true);
        return problems;
    }

    /// <summary>The second folder: picked (it gets the newest copy right away), or none any more.</summary>
    internal async Task SetBackupFolderAsync(string folder)
    {
        Settings.Backup = new BackupSettings { Automatic = Settings.Backup.Automatic, Folder = folder, LastCopied = DateTime.Now };
        BackupProblem = null;
        SaveSettings();
        await CopyBackupAsync();
    }

    private static readonly TimeSpan LongWithoutCopy = TimeSpan.FromDays(7);

    private async Task CopyBackupAsync()
    {
        string folder = Settings.Backup.Folder;
        if (folder.Length == 0) { BackupProblem = null; return; }
        string? why = await Task.Run(() => // a network folder can take its time
        {
            try { _backups.CopyTo(folder); return null; }
            catch (Exception ex) { return ex.Message; }
        });
        var b = Settings.Backup;
        if (b.Folder != folder) return; // another one was picked meanwhile
        if (why is not null && why != BackupProblem) Log.Warn($"Backup: the copy for {folder} couldn't be made: {why}");
        BackupProblem = why;
        if (why is null) (b.LastCopied, b.Warned) = (DateTime.Now, false);
        else if (!b.Warned && DateTime.Now - (b.LastCopied ??= DateTime.Now) > LongWithoutCopy)
        {
            b.Warned = true;
            ShowAlert("Your backup folder can't be reached", $"{folder} hasn't got a new copy of your GearTray settings since {b.LastCopied:d MMMM}: {why}. The copies in GearTray's own folder are fine.", tab: "general");
        }
        SettingsStore.Save(Settings);
    }
}
