using GearTray.Util;

namespace GearTray.UI;

/// <summary>The tray's part in updates: asking once a day whether there's a newer .NET, saying so, and starting update.bat.</summary>
public sealed partial class TrayContext
{
    private long _askAgainAt; // after a failure: not before this (Environment.TickCount64)
    private bool _asking;

    /// <summary>Why the last check didn't work, or null.</summary>
    public string? UpdateProblem { get; private set; }

    /// <summary>There's a newer .NET than the one inside this GearTray, as far as the last check knows.</summary>
    public bool UpdateWaiting => DotnetUpdate.IsNewer(Settings.Updates.Newest, DotnetUpdate.Inside);

    /// <summary>Every minute; asks Microsoft once a day.</summary>
    private async void CheckForUpdate()
    {
        if (PreviewOnly || _exiting || !Settings.Updates.Check || Environment.TickCount64 < _askAgainAt
            || DotnetUpdate.AskedLately(Settings.Updates.LastChecked, DateTime.Now)) return;
        await AskForUpdateAsync();
        var u = Settings.Updates;
        if (UpdateProblem is not null || !UpdateWaiting || u.Told == u.Newest || _exiting) return;
        u.Told = u.Newest;
        SettingsStore.Save(Settings);
        ShowAlert("There's a newer .NET for GearTray",
            $".NET {u.Newest} is out{(u.Security ? " and fixes security holes" : "")}. This GearTray has {DotnetUpdate.Inside} inside, and only building it again changes that. Click to update.", tab: "general");
    }

    /// <summary>Asks now; Settings.Updates holds the answer, or UpdateProblem why there's none.</summary>
    internal async Task AskForUpdateAsync()
    {
        if (_asking) return;
        _asking = true;
        try
        {
            var answer = await DotnetUpdate.AskAsync();
            var u = Settings.Updates;
            (u.Newest, u.Security, u.SupportEnds, u.LastChecked) = (answer.Newest, answer.Security, answer.SupportEnds, DateTime.Now);
            UpdateProblem = null;
            SettingsStore.Save(Settings);
            Log.Info($"Newest .NET: {answer.Newest} (inside: {DotnetUpdate.Inside})");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or IOException)
        {
            string why = ex is TaskCanceledException ? "Microsoft's server didn't answer in time" : ex.Message;
            if (why != UpdateProblem) Log.Warn($"Looking for a newer .NET: {why}. Trying again every hour");
            UpdateProblem = why;
            _askAgainAt = Environment.TickCount64 + 3_600_000;
        }
        finally { _asking = false; }
    }

    /// <summary>
    /// Opens update.bat in the folder GearTray was built in, as a double-click would: with the user's normal rights, since
    /// any program can change that folder. It builds, checks and scans the new exe, and asks for admin rights itself.
    /// </summary>
    /// <returns>Null when it's open, else why not.</returns>
    internal static string? StartUpdate()
    {
        // The build replaces publish\GearTray.exe, which it can't while that very file runs.
        if (Elevation.SourceOf(Elevation.ExePath) is { } here) return $"This GearTray runs from the folder it's built into. Exit it, then run {Path.Combine(here, "update.bat")}.";
        if (Elevation.SourceFolder() is not { } folder) return "GearTray doesn't know the folder it was built in. Run update.bat there.";
        string bat = Path.Combine(folder, "update.bat");
        if (!File.Exists(bat)) return $"{bat} isn't there any more. If you moved the folder, run update.bat in it.";
        try { ShellOpen.Open(bat); Log.Info("Update started"); return null; }
        catch (Exception ex) { Log.Warn("Update: " + ex.Message); return $"It couldn't be opened ({ex.Message}). Run {bat} yourself."; }
    }
}
