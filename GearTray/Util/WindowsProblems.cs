using System.Diagnostics.Eventing.Reader;

namespace GearTray.Util;

/// <summary>
/// Reads the noteworthy entries of Windows' System and Application event logs since a moment: unexpected shutdowns,
/// blue screens, hardware (WHEA) errors, GPU driver resets, disk errors, program crashes and hangs, installed
/// updates, and boot/shutdown times. A filtered query (only these sources and ids, only after the moment), run on the
/// history's hourly upkeep. Only crashes of games (and GearTray) are kept, with the program and module names, never
/// paths or command lines; other programs' crashes are skipped, as GearTray doesn't record which programs are used.
/// </summary>
public static class WindowsProblems
{
    private const string SystemFilter =
        "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41)" +
        " or (Provider[@Name='EventLog'] and EventID=6008)" +
        " or (Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001)" +
        " or Provider[@Name='Microsoft-Windows-WHEA-Logger']" +
        " or (Provider[@Name='nvlddmkm'] and (Level=1 or Level=2 or Level=3))" +
        " or (Provider[@Name='Display'] and EventID=4101)" +
        " or ((Provider[@Name='disk'] or Provider[@Name='stornvme'] or Provider[@Name='storahci'] or Provider[@Name='Ntfs']) and (Level=1 or Level=2))" +
        " or (Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] and EventID=19)" +
        " or (Provider[@Name='Microsoft-Windows-Kernel-General'] and (EventID=12 or EventID=13))";
    private const string ApplicationFilter = "(Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002)";

    /// <summary>
    /// Calls write(time, kind, text) for each entry after since, oldest first; returns the newest time seen (or since).
    /// isGame(path) picks the program crashes that are kept: games (and GearTray itself), never other programs.
    /// </summary>
    public static DateTime Read(DateTime since, Action<DateTime, string, string> write, Func<string, bool> isGame)
    {
        _isGame = isGame;
        var found = new List<(DateTime Time, string Kind, string Text)>();
        foreach (var (log, filter) in new[] { ("System", SystemFilter), ("Application", ApplicationFilter) })
        {
            string utc = since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            var query = new EventLogQuery(log, PathType.LogName, $"*[System[TimeCreated[@SystemTime>'{utc}'] and ({filter})]]");
            try
            {
                using var reader = new EventLogReader(query);
                for (var e = reader.ReadEvent(); e is not null; e = reader.ReadEvent())
                    using (e)
                    {
                        if (e.TimeCreated is not DateTime t) continue;
                        if (Describe(e) is var (kind, text)) found.Add((t, kind, text));
                    }
            }
            catch (Exception ex) { Log.Warn($"Windows event log ({log}): {ex.Message}"); }
        }
        var newest = since;
        foreach (var (time, kind, text) in found.OrderBy(f => f.Time))
        {
            write(time, kind, text);
            if (time > newest) newest = time;
        }
        return newest;
    }

    [ThreadStatic] private static Func<string, bool>? _isGame;

    /// <summary>A crashed program counts when it's a game (by its path) or GearTray.</summary>
    private static bool Keep(string? name, string? path) =>
        string.Equals(name, "GearTray.exe", StringComparison.OrdinalIgnoreCase) || (_isGame is { } g && g(path ?? name ?? ""));

    private static (string Kind, string Text)? Describe(EventRecord e)
    {
        string provider = e.ProviderName ?? "";
        int id = e.Id;
        string? Prop(int i) => e.Properties.Count > i ? e.Properties[i].Value?.ToString() : null;
        switch (provider)
        {
            case "Microsoft-Windows-Kernel-Power":
                return ("shutdown", "Unexpected restart or power loss (Windows wasn't shut down cleanly: a crash, freeze or power cut)");
            case "EventLog":
                return ("shutdown", "The previous shutdown was unexpected");
            case "Microsoft-Windows-WER-SystemErrorReporting":
                return ("crash", "Blue screen: " + FirstLines(e, 1));
            case "Microsoft-Windows-WHEA-Logger":
                return ("hardware", $"{(e.Level is 1 or 2 ? "Fatal" : "Corrected")} hardware error: {WheaDetail(e)}");
            case "nvlddmkm":
                return ("driver", $"NVIDIA driver error (nvlddmkm event {id})");
            case "Display":
                return ("driver", "The display driver stopped responding and recovered");
            case "disk" or "stornvme" or "storahci" or "Ntfs":
                return ("disk", $"{provider} error {id}: {FirstLines(e, 1)}");
            case "Microsoft-Windows-WindowsUpdateClient":
            {
                // Windows updates and drivers; not the daily virus definitions or Store app updates ("9NBLGGH4NNS1-…").
                string u = Prop(0) ?? "";
                if (u.Contains("Security Intelligence Update", StringComparison.OrdinalIgnoreCase)
                    || System.Text.RegularExpressions.Regex.IsMatch(u, "^[0-9][A-Z0-9]{11}-")) return null;
                return ("update", u.Length > 0 ? "Installed: " + u : "An update was installed");
            }
            case "Microsoft-Windows-Kernel-General":
                return ("power", id == 12 ? "Windows started" : "Windows shut down");
            case "Application Error":
                if (!Keep(Prop(0), Prop(10))) return null;
                return ("crash", $"{Prop(0) ?? "A program"} crashed in {Prop(3) ?? "?"} (code {Prop(6) ?? "?"})");
            case "Application Hang":
                if (!Keep(Prop(0), Prop(5))) return null;
                return ("crash", $"{Prop(0) ?? "A program"} stopped responding and was closed");
        }
        return null;
    }

    /// <summary>Which part reported a WHEA error ("Component: PCI Express Root Port; Error Source: …").</summary>
    private static string WheaDetail(EventRecord e)
    {
        string? text;
        try { text = e.FormatDescription(); }
        catch (Exception) { text = null; }
        if (string.IsNullOrWhiteSpace(text)) return $"event {e.Id}";
        var parts = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l.Contains("omponent", StringComparison.Ordinal) || l.StartsWith("Error Source", StringComparison.Ordinal)).Take(2).ToList();
        string joined = parts.Count > 0 ? string.Join("; ", parts) : text.Split('\n')[0].Trim();
        return joined.Length > 200 ? joined[..200] + "…" : joined;
    }

    /// <summary>The first lines of the event's message, joined and cut to 200 characters.</summary>
    private static string FirstLines(EventRecord e, int lines)
    {
        string? text;
        try { text = e.FormatDescription(); }
        catch (Exception) { text = null; }
        if (string.IsNullOrWhiteSpace(text)) return $"event {e.Id}";
        var parts = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(lines);
        string joined = string.Join(" ", parts);
        return joined.Length > 200 ? joined[..200] + "…" : joined;
    }
}
