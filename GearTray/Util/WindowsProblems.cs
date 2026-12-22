using System.Diagnostics.Eventing.Reader;

namespace GearTray.Util;

/// <summary>
/// Reads the noteworthy entries of Windows' System and Application event logs since a moment: unexpected shutdowns,
/// blue screens, hardware (WHEA) errors, GPU driver resets, disk errors, program crashes and hangs, installed
/// updates, and boot/shutdown times. A filtered query (only these sources and ids, only after the moment), run on the
/// history's hourly upkeep. Only crashes of games (and GearTray) are kept, with the program and module names, never
/// paths or command lines; other programs' crashes are skipped, as GearTray doesn't record which programs are used.
/// ReadDefender does the same for Microsoft Defender's own log (what it found and did, with the file).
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
            var query = new EventLogQuery(log, PathType.LogName, $"*[System[{After(since)} and ({filter})]]");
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
        return Report(found, since, write);
    }

    /// <summary>
    /// Writes what was found, oldest first and without repeats; the newest time seen is where the next reading starts. A
    /// repeat that was left out counts for that too, or the next reading would find it alone and write it after all.
    /// </summary>
    internal static DateTime Report(List<(DateTime Time, string Kind, string Text)> found, DateTime since, Action<DateTime, string, string> write)
    {
        foreach (var (time, kind, text) in WithoutRepeats(found)) write(time, kind, text);
        return found.Select(f => f.Time).Append(Mark(since)).Max();
    }

    /// <summary>
    /// The part of a query for "after since, up to now". Up to now, because the newest time seen is where the next reading
    /// starts: an event stamped ahead of time (the clock was wrong for a while, as it often is while Windows is set up)
    /// would otherwise hide everything until that time. It's read once the clock gets there.
    /// </summary>
    private static string After(DateTime since)
    {
        static string Utc(DateTime t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        return $"TimeCreated[@SystemTime>'{Utc(Mark(since))}' and @SystemTime<='{Utc(DateTime.Now)}']";
    }

    /// <summary>A mark ahead of the clock (from before it was set right) counts as now.</summary>
    internal static DateTime Mark(DateTime since) => since > DateTime.Now ? DateTime.Now : since;

    private const string PowerLoss = "Unexpected restart or power loss (Windows wasn't shut down cleanly: a crash, freeze or power cut)";
    private const string WasUnexpected = "The previous shutdown was unexpected";

    /// <summary>
    /// Oldest first. At the start after a crash or power cut two parts of Windows each report it; it's one problem, so the
    /// second report (which says less) is left out when the first is there.
    /// </summary>
    internal static List<(DateTime Time, string Kind, string Text)> WithoutRepeats(List<(DateTime Time, string Kind, string Text)> found) =>
        found.Where(f => f.Text != WasUnexpected || !found.Any(o => o.Text == PowerLoss && (o.Time - f.Time).Duration() < TimeSpan.FromMinutes(10)))
            .OrderBy(f => f.Time).ToList();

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
                return ("shutdown", PowerLoss);
            case "EventLog":
                return ("shutdown", WasUnexpected);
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

    // ---------- Microsoft Defender ----------

    private const string DefenderLog = "Microsoft-Windows-Windows Defender/Operational";
    private const string DefenderFilter = "EventID=1116 or EventID=1117 or EventID=1118 or EventID=1119 or EventID=1009" +
                                          " or EventID=5001 or EventID=5010 or EventID=5012 or EventID=5013 or EventID=5007";
    private const string ExclusionKey = @"HKLM\SOFTWARE\Microsoft\Windows Defender\Exclusions\";
    private const string NoLongerSkips = "Defender no longer skips";

    /// <summary>
    /// What Microsoft Defender found and did, from its own log, as "security" events: a threat found (its name, severity
    /// and file) and what was done about it, a clean-up that failed, a file restored from quarantine, protection being
    /// switched off, tamper protection stopping a change, and exclusions (files, folders and programs Defender doesn't
    /// scan) being added or removed, one line per change at once. Defender's many other setting changes are skipped.
    /// Calls write(time, "security", text), oldest first; returns the newest time seen (or since).
    /// </summary>
    public static DateTime ReadDefender(DateTime since, Action<DateTime, string, string> write)
    {
        var found = new List<(DateTime Time, string Text, string? DetectionId)>();
        var acted = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // detections something was done about
        var exclusions = new Dictionary<(DateTime Second, bool Added), List<(string Label, string Item)>>();
        var newest = Mark(since);
        var query = new EventLogQuery(DefenderLog, PathType.LogName, $"*[System[{After(since)} and ({DefenderFilter})]]");
        try
        {
            using var reader = new EventLogReader(query);
            for (var e = reader.ReadEvent(); e is not null; e = reader.ReadEvent())
                using (e)
                {
                    if (e.TimeCreated is not DateTime t) continue;
                    if (t > newest) newest = t;
                    if (e.Id == 5007)
                    {
                        // Positional: Product Name, Product Version, Old Value, New Value. Only exclusions are kept.
                        string old = e.Properties.Count > 2 ? e.Properties[2].Value?.ToString() ?? "" : "";
                        string now = e.Properties.Count > 3 ? e.Properties[3].Value?.ToString() ?? "" : "";
                        bool added = now.StartsWith(ExclusionKey, StringComparison.OrdinalIgnoreCase);
                        if (!added && !old.StartsWith(ExclusionKey, StringComparison.OrdinalIgnoreCase)) continue;
                        var second = new DateTime(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, t.Kind);
                        if (!exclusions.TryGetValue((second, added), out var items)) exclusions[(second, added)] = items = [];
                        items.Add(Exclusion(added ? now : old));
                        continue;
                    }
                    var d = Data(e);
                    string? id = d.GetValueOrDefault("Detection ID");
                    if ((e.Id is 1117 or 1118 or 1119) && id is not null) acted.Add(id);
                    if (DescribeDefender(e.Id, d) is string text) found.Add((t, text, e.Id == 1116 ? id : null));
                }
        }
        catch (EventLogNotFoundException) { return since; } // no Defender log on this PC
        catch (Exception ex) { Log.Warn($"Windows event log (Defender): {ex.Message}"); }

        foreach (var ((second, added), items) in exclusions)
        {
            // Programs first: a program skipped by Defender is the riskiest kind of exclusion.
            var ordered = items.OrderBy(i => i.Label.StartsWith("the program", StringComparison.Ordinal) ? 0 : 1).ToList();
            static string Named((string Label, string Item) i) => i.Item.Length > 0 ? $"{i.Label} {i.Item}" : i.Label; // an address has no item
            string text = $"{(added ? "Defender now skips" : NoLongerSkips)} {Named(ordered[0])}";
            if (ordered.Count > 1) text += $" and {ordered.Count - 1} more: " + string.Join("; ", ordered.Skip(1).Select(i => i.Item.Length > 0 ? i.Item : i.Label));
            found.Add((second, Cut(text, 600), null));
        }
        // A threat found and then dealt with shows once, as what was done about it.
        foreach (var (time, text, _) in found.Where(f => f.DetectionId is null || !acted.Contains(f.DetectionId)).OrderBy(f => f.Time))
            write(time, "security", text);
        return newest;
    }

    /// <summary>Scans shorter than this aren't written: the daily quick scan takes about 35 seconds.</summary>
    public static readonly TimeSpan MinScan = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Microsoft Defender's scans of a minute or longer, as "background" events at the time they started: which scan,
    /// how long, what started it, and whether it was stopped early. Calls write(start, "background", text), oldest first;
    /// returns the newest time seen (or since).
    /// </summary>
    public static DateTime ReadDefenderScans(DateTime since, Action<DateTime, string, string> write)
    {
        var started = new Dictionary<string, (DateTime Time, string Trigger)>(StringComparer.OrdinalIgnoreCase);
        var found = new List<(DateTime Start, string Text)>();
        var newest = Mark(since);
        var query = new EventLogQuery(DefenderLog, PathType.LogName, $"*[System[{After(since)} and (EventID=1000 or EventID=1001 or EventID=1002)]]");
        try
        {
            using var reader = new EventLogReader(query);
            for (var e = reader.ReadEvent(); e is not null; e = reader.ReadEvent())
                using (e)
                {
                    if (e.TimeCreated is not DateTime t) continue;
                    if (t > newest) newest = t;
                    var d = Data(e);
                    string id = d.GetValueOrDefault("Scan ID") ?? "";
                    if (e.Id == 1000) { started[id] = (t, d.GetValueOrDefault("Scan Trigger") ?? ""); continue; }
                    TimeSpan length;
                    DateTime start;
                    string trigger = "";
                    if (started.TryGetValue(id, out var s)) { start = s.Time; length = t - s.Time; trigger = s.Trigger; }
                    else
                    {
                        // Started before since: the finished scan says how long it took (a stopped one doesn't).
                        int Num(string k) => int.TryParse(d.GetValueOrDefault(k), out int v) ? v : 0;
                        length = new TimeSpan(Num("Scan Time Hours"), Num("Scan Time Minutes"), Num("Scan Time Seconds"));
                        start = t - length;
                    }
                    if (length < MinScan) continue;
                    string scan = (d.GetValueOrDefault("Scan Parameters") ?? "").ToLowerInvariant() switch
                    {
                        "full scan" => "full scan",
                        "quick scan" => "quick scan",
                        "custom scan" => "scan of chosen files",
                        var other => other.Length > 0 ? other : "scan",
                    };
                    string why = trigger.ToLowerInvariant() switch
                    {
                        "" => "",
                        "on demand" => ", started by hand or by a program",
                        "scheduled maintenance" or "scheduled" => ", scheduled",
                        var other => $", started by: {other}",
                    };
                    string how = e.Id == 1001 ? "ran for" : "was stopped after";
                    found.Add((start, $"Defender's {scan} {how} {History.Duration(length)}{why}"));
                }
        }
        catch (EventLogNotFoundException) { return since; }
        catch (Exception ex) { Log.Warn($"Windows event log (Defender scans): {ex.Message}"); }
        foreach (var (start, text) in found.OrderBy(f => f.Start)) write(start, "background", text);
        return newest;
    }

    /// <summary>
    /// Whether a security event is something to look at (a threat, protection off, an exclusion added…) rather than good
    /// news (an exclusion removed).
    /// </summary>
    public static bool IsSecurityAlert(string text) => !text.StartsWith(NoLongerSkips, StringComparison.Ordinal);

    private static string? DescribeDefender(int id, Dictionary<string, string> d)
    {
        string threat = d.GetValueOrDefault("Threat Name") is { Length: > 0 } n ? n : "a threat";
        string severity = d.GetValueOrDefault("Severity Name") is { Length: > 0 } s ? $" ({s.ToLowerInvariant()})" : "";
        string path = DefenderPath(d.GetValueOrDefault("Path"));
        string where = path.Length > 0 ? ": " + path : "";
        string process = d.GetValueOrDefault("Process Name") is { Length: > 0 } p && !p.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
            ? $" (used by {HideProfile(p)})" : "";
        switch (id)
        {
            case 1116:
                return Cut($"Defender found {threat}{severity}{where}{process}", 600);
            case 1117:
            {
                // By its number (Defender's ThreatDefaultAction values): the name comes in Windows' language.
                string action = d.GetValueOrDefault("Action Name") ?? "";
                string did = (d.GetValueOrDefault("Action ID") ?? "", action.ToLowerInvariant()) switch
                {
                    ("2", _) or (_, "quarantine") => "quarantined",
                    ("3", _) or (_, "remove") => "removed",
                    ("1", _) or (_, "clean") => "cleaned",
                    ("10", _) or (_, "block") => "blocked",
                    ("6", _) or (_, "allow") => "found and allowed",
                    (_, "") => "dealt with",
                    _ => $"found ({action})",
                };
                return Cut($"Defender {did} {threat}{severity}{where}{process}", 600);
            }
            case 1118 or 1119:
            {
                string error = d.GetValueOrDefault("Error Description")?.Trim() is { Length: > 0 } err ? $" ({err.TrimEnd('.')})" : "";
                return Cut($"Defender found {threat}{severity} and couldn't deal with it{error}{where}{process}", 600);
            }
            case 1009:
                return Cut($"Restored from Defender's quarantine: {threat}{severity}{where}", 600);
            case 5001:
                return "Defender's real-time protection was turned off";
            case 5010:
                return "Defender's scanning for malware and other unwanted software was turned off";
            case 5012:
                return "Defender's scanning for viruses was turned off";
            case 5013:
            {
                // "Value" is the setting ("HKLM\…\Real-Time Protection\DisableRealtimeMonitoring = 0x1"). An address
                // among the exclusions stays out, as the history never records network addresses.
                string what = d.GetValueOrDefault("Value") ?? "";
                if (what.Contains(@"\Exclusions\IpAddresses\", StringComparison.OrdinalIgnoreCase)) what = "an address excluded from its scans";
                return Cut("Tamper protection stopped a change to Defender's settings" + (what.Length > 0 ? ": " + HideProfile(what) : ""), 600);
            }
        }
        return null;
    }

    /// <summary>"…\Exclusions\Paths\C:\x = 0x0" → ("the file or folder", "C:\x"); programs, file types and addresses likewise.</summary>
    private static (string Label, string Item) Exclusion(string value)
    {
        string rest = value[ExclusionKey.Length..];
        int eq = rest.LastIndexOf(" = ", StringComparison.Ordinal);
        if (eq >= 0) rest = rest[..eq];
        int slash = rest.IndexOf('\\');
        string kind = slash < 0 ? rest : rest[..slash], item = slash < 0 ? "" : rest[(slash + 1)..];
        if (item.StartsWith(@"\\?\", StringComparison.Ordinal)) item = item[4..];
        item = HideProfile(item);
        return kind.ToLowerInvariant() switch
        {
            "paths" => ("the file or folder", item),
            "temporarypaths" => ("the file", item + " (for now: it was restored or allowed)"),
            "processes" => ("the program", item),
            "extensions" => ("the file type", item),
            "ipaddresses" => ("an address", ""), // the history never records network addresses
            _ => ($"the {kind}", item),
        };
    }

    /// <summary>
    /// Defender's "file:_C:\x; containerfile:_C:\y" as "C:\x; C:\y". Each path is cut at its first "|": a downloaded
    /// file reads "webfile:_C:\…\x.exe|https://site/x.exe|pid:…", and the history never records network addresses
    /// (a part that is only an address is left out). The user's profile folder is written as %USERPROFILE%.
    /// </summary>
    private static string DefenderPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var parts = System.Text.RegularExpressions.Regex.Replace(path.Trim(), @"\b[A-Za-z]+:_", "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.IndexOf('|') is int bar and >= 0 ? p[..bar].Trim() : p)
            .Where(p => p.Length > 0 && !p.Contains("://", StringComparison.Ordinal))
            .Select(HideProfile);
        return string.Join("; ", parts);
    }

    /// <summary>The user's profile folder anywhere in a text, by drive letter or as Windows names the disk ("\Device\HarddiskVolume3\Users\name").</summary>
    private static readonly System.Text.RegularExpressions.Regex? Profile = ProfilePattern(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private static System.Text.RegularExpressions.Regex? ProfilePattern(string folder)
    {
        folder = folder.TrimEnd('\\');
        if (folder.Length < 4 || folder[1] != ':') return null;
        return new($@"(?:{folder[0]}:|\\Device\\HarddiskVolume\d+){System.Text.RegularExpressions.Regex.Escape(folder[2..])}(?![^\\""';,*|= ])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    /// <summary>"C:\Users\name\Downloads\x.exe" as "%USERPROFILE%\Downloads\x.exe".</summary>
    internal static string HideProfile(string path) => Profile?.Replace(path, "%USERPROFILE%") ?? path;

    /// <summary>The event's named data fields (Defender names every field; reading them by name survives new versions).</summary>
    private static Dictionary<string, string> Data(EventRecord e)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var root = System.Xml.Linq.XElement.Parse(e.ToXml());
            foreach (var el in root.Descendants().Where(x => x.Name.LocalName == "Data"))
                if (el.Attribute("Name")?.Value is string name) d[name] = el.Value;
        }
        catch (Exception) { }
        return d;
    }

    private static string Cut(string s, int max) => s.Length > max ? s[..max] + "…" : s;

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
