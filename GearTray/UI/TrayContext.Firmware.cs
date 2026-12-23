using GearTray.Devices;
using GearTray.Util;

namespace GearTray.UI;

/// <summary>The tray's part in firmware: looking once a week whether there's something newer, and saying so. It updates nothing.</summary>
public sealed partial class TrayContext
{
    private long _firmwareAgainAt; // after a failure: not before this (Environment.TickCount64)
    private bool _firmwareAsking;

    /// <summary>Why the last look didn't work, or null.</summary>
    public string? FirmwareProblem { get; private set; }

    /// <summary>The connected mouse's name, or null.</summary>
    internal string? MouseName => Devices.Get<RogOmniMouse>() is { Connected: true, Model.Name: { } name } ? name : null;

    /// <summary>Every minute; asks once a week, and when there's another mouse. Not during a game: the controller is asked too.</summary>
    private async void CheckForFirmware()
    {
        var f = Settings.Firmware;
        if (PreviewOnly || _exiting || !f.Check || Environment.TickCount64 < _firmwareAgainAt || _games?.RunningGame() is not null) return;
        bool otherMouse = MouseName is { } mouse && FirmwareCheck.Listed(mouse) is not null && f.Mouse.Of != mouse;
        if (DotnetUpdate.AskedLately(f.LastChecked, DateTime.Now, FirmwareCheck.Days) && !otherMouse) return;
        await AskForFirmwareAsync();
    }

    /// <summary>Looks now. Settings.Firmware holds what was found, FirmwareProblem why not everything was; what's new is told once.</summary>
    internal async Task AskForFirmwareAsync()
    {
        if (_firmwareAsking || PreviewOnly) return;
        _firmwareAsking = true;
        try
        {
            var f = Settings.Firmware;
            var problems = new List<string>();
            var news = new List<(string Title, string Text)>();
            async Task Try(string what, Func<Task> look)
            {
                try { await look(); }
                catch (Exception ex) { problems.Add($"{what}: {(ex is TaskCanceledException ? "ASUS's server didn't answer in time" : ex.Message)}"); }
            }

            await Try("motherboard", async () =>
            {
                if (FirmwareCheck.Motherboard() is not var (board, bios)) return;
                if (FirmwareCheck.Take(f.Motherboard, board, await FirmwareCheck.NewestBiosAsync(board), bios, DateTime.Now))
                    news.Add(("There's a newer BIOS for your motherboard", $"ASUS has {f.Motherboard.Newest}, you have {bios}. Updating is up to you, and usually resets the BIOS settings, the memory's speed among them. Click for more."));
            });
            await Try("mouse", async () =>
            {
                if ((MouseName ?? f.Mouse.Of) is not { Length: > 0 } mouse || FirmwareCheck.Listed(mouse) is not { } listed) return;
                if (FirmwareCheck.Take(f.Mouse, mouse, await FirmwareCheck.NewestForMouseAsync(listed), null, DateTime.Now))
                    news.Add(("There's new firmware for your mouse", $"ASUS has brought out {f.Mouse.Newest} for the {mouse}. GearTray can't install it. Click for more."));
            });
            await Try("controller", async () =>
            {
                if (NoteController(await Task.Run(() => XboxGip.Devices())))
                    news.Add(("Your Xbox controller has old firmware", $"It has {f.Controller.Newest}, from before 2021. If it works well, you can leave it. The Xbox Accessories app updates it, by cable. Click for more."));
            });
            string[] unchecked_ = [.. new GearDevice?[] { Devices.Get<RazerHuntsmanElite>(), Devices.Get<ArctisNovaProWireless>(), Devices.Get<WacomIntuos>() }.Where(d => d is { Connected: true }).Select(d => d!.Name)];
            if (unchecked_.Length > 0 && FirmwareCheck.TimeToLook(f, DateTime.Now))
                news.Add(("Time to look for newer firmware", $"GearTray can't check the {string.Join(" and the ", unchecked_)} for you. If one gives you trouble, look on its maker's page. Click for the links."));
            if (_exiting) return;

            string? why = problems.Count > 0 ? string.Join("; ", problems) : null;
            if (why is null) f.LastChecked = DateTime.Now;
            else
            {
                if (why != FirmwareProblem) Log.Warn($"Looking for newer firmware: {why}. Trying again every hour");
                _firmwareAgainAt = Environment.TickCount64 + 3_600_000;
            }
            FirmwareProblem = why;
            SettingsStore.Save(Settings);
            Log.Info($"Newest firmware: BIOS {Or(f.Motherboard.Newest)}, mouse {Or(f.Mouse.Newest)}; old controller firmware: {Or(f.Controller.Newest)}");
            // One notification: Windows shows only the last of several.
            if (news.Count == 1) ShowAlert(news[0].Title, news[0].Text, tab: FirmwareCheck.Target);
            else if (news.Count > 1) ShowAlert("About your devices' firmware", string.Join("\n", news.Select(n => n.Title)) + "\nClick for more.", tab: FirmwareCheck.Target);

            static string Or(string version) => version.Length > 0 ? version : "none known";
        }
        finally { _firmwareAsking = false; }
    }

    /// <summary>What a controller that says its firmware has: true when it's old and that hasn't been told yet. One that isn't connected changes nothing.</summary>
    internal bool NoteController(IReadOnlyList<GipDevice> devices)
    {
        var note = Settings.Firmware.Controller;
        if (!devices.Any(d => d.Firmware is not null)) return false;
        string old = FirmwareCheck.OldController(devices) ?? "";
        if (note.Newest == old) return false;
        (note.Newest, note.Noticed) = (old, old.Length > 0 ? DateTime.Now : null);
        return old.Length > 0;
    }
}
