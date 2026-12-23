using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GearTray.Devices;

namespace GearTray.Util;

/// <summary>
/// The dated copies of everything GearTray sets: its own settings, and what the mouse and the headset keep themselves. A
/// copy is a settings file (settings.json's own JSON, so it can also be imported) with one more part, "Devices". The
/// newest 20 are kept in GearTray's own folder and, if the user picked one, in a second folder. GearTray writes there
/// with the user's normal rights (see AsUser).
/// </summary>
/// <param name="clock">For the checks; else the PC's.</param>
internal sealed class Backups(string folder, Func<DateTime>? clock = null)
{
    public const int Keep = 20;
    /// <summary>Of these, the newest of each of so many days: an evening of changes doesn't push out the days before.</summary>
    public const int KeepDays = 10;
    private DateTime Now => clock?.Invoke() ?? DateTime.Now;
    private const string DevicesPart = "Devices";
    private static readonly Regex OurName = new(@"^GearTray \d{4}-\d\d-\d\d \d\d\.\d\d\.\d\d\.json$");

    public string Folder => folder;

    /// <summary>The copies, newest first. One from the future (the clock was ahead) goes last: it isn't the newest.</summary>
    public List<(string Path, DateTime Made)> List() => List(folder, Now);

    private static List<(string Path, DateTime Made)> List(string dir, DateTime now)
    {
        if (!Directory.Exists(dir)) return [];
        return [.. Directory.EnumerateFiles(dir, "GearTray *.json").Select(p => (Path: p, Name: Path.GetFileName(p))).Where(f => OurName.IsMatch(f.Name))
            .Select(f => (f.Path, Made: DateTime.TryParseExact(f.Name[9..^5], "yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var made) ? made : default))
            .Where(f => f.Made != default).OrderBy(f => f.Made > now).ThenByDescending(f => f.Made)];
    }

    // ---------- the file ----------

    /// <summary>Settings and devices as one JSON file.</summary>
    public static string Compose(AppSettings settings, DeviceBackup? devices)
    {
        var root = JsonSerializer.SerializeToNode(settings, SettingsStore.Json)!.AsObject();
        if (devices is { Mouse: not null } or { Headset: not null }) root[DevicesPart] = JsonSerializer.SerializeToNode(devices, SettingsStore.Json);
        return root.ToJsonString(SettingsStore.Json);
    }

    /// <summary>
    /// A copy, or any settings file. Devices is null for one without that part (an export from before 0.27.0), or whose
    /// part can't be read: then the settings are still good. Throws as SettingsStore.Import does.
    /// </summary>
    public static (AppSettings Settings, DeviceBackup? Devices, List<SettingFix> Fixes) Read(string path)
    {
        var settings = SettingsStore.Import<AppSettings>(path, out var fixes);
        DeviceBackup? devices = null;
        try
        {
            devices = JsonNode.Parse(File.ReadAllText(path))?[DevicesPart]?.Deserialize<DeviceBackup>(SettingsStore.Json);
            if (devices is not null) fixes.AddRange(SettingsRepair.Run(devices).Select(f => f with { Setting = $"{DevicesPart}.{f.Setting}" }));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            devices = null;
            fixes.Add(new(DevicesPart, "can't be read", LeftOut));
        }
        return (settings, devices, fixes);
    }

    private const string LeftOut = "the mouse and headset are left out";

    /// <summary>GearTray's own notes, which nobody sets.</summary>
    private static readonly string[] Notes =
        ["HeadsetSound.WasOn", "HeadsetScreen.WasShowing", "KeyboardTurnedDown", "Backup.LastCopied", "Backup.Warned", 
         "Updates.Told", "Updates.LastChecked", "Updates.Newest", "Updates.Security", "Updates.SupportEnds"];
    /// <summary>Switched back and forth in everyday use: in every copy, but no reason to make one.</summary>
    private static readonly Regex Everyday = new(@"^(LightsOff|KeyboardFeatures\.GameModeManual|Devices\.Headset\.Noise|Devices\.Mouse\.Profiles\.\d+\.Stage)$");

    /// <summary>What a copy is about, as "Path" → value: the same in two copies means there's no need for the second.</summary>
    internal static SortedDictionary<string, string> Lasting(string json)
    {
        var all = Settled(json);
        foreach (string path in all.Keys.Where(k => Everyday.IsMatch(k)).ToList()) all.Remove(path);
        return all;
    }

    /// <summary>Every setting of a copy that somebody set, as "Path" → value.</summary>
    internal static SortedDictionary<string, string> Settled(string json)
    {
        var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
        void Walk(JsonNode? node, string path)
        {
            switch (node)
            {
                case JsonObject o:
                    foreach (var (name, child) in o) Walk(child, path.Length == 0 ? name : $"{path}.{name}");
                    break;
                case JsonArray a when a.Any(x => x is JsonObject):
                    for (int i = 0; i < a.Count; i++) Walk(a[i], $"{path}.{i + 1}");
                    break;
                default:
                    if (!Notes.Contains(path) && !(path.StartsWith("Firmware.", StringComparison.Ordinal) && path != "Firmware.Check") && !(path.StartsWith(DevicesPart + ".", StringComparison.Ordinal) && path.EndsWith(".ReadAt", StringComparison.Ordinal)))
                        all[path] = node is null ? "nothing" : node is JsonArray list ? string.Join(", ", list.Select(x => x?.ToString() ?? "nothing")) : node.ToString();
                    break;
            }
        }
        Walk(JsonNode.Parse(json), "");
        return all;
    }

    /// <summary>What would change in GearTray's settings, a line each. Long values are cut: macros are shown whole apart from this.</summary>
    public static List<string> Changes(AppSettings now, AppSettings then)
    {
        var a = Settled(Compose(now, null));
        var b = Settled(Compose(then, null));
        static string Short(string? v) => v is null ? "not there" : v.Length == 0 ? "empty" : v.Length <= 60 ? v : v[..59] + "…";
        return [.. a.Keys.Union(b.Keys).Order(StringComparer.Ordinal).Where(k => a.GetValueOrDefault(k) != b.GetValueOrDefault(k))
            .Select(k => $"{k}: {Short(a.GetValueOrDefault(k))} → {Short(b.GetValueOrDefault(k))}")];
    }

    // ---------- keeping copies ----------

    /// <summary>Makes a copy if anything was set since the newest one.</summary>
    /// <returns>The new copy, or null when the newest one still says it all.</returns>
    public string? Save(AppSettings settings, DeviceBackup? devices, DateTime now)
    {
        string text = Compose(settings, devices);
        if (List() is [var newest, ..])
        {
            try { if (Lasting(File.ReadAllText(newest.Path)).SequenceEqual(Lasting(text))) return null; }
            catch (Exception ex) when (ex is JsonException or IOException) { Log.Warn($"Backup: {Path.GetFileName(newest.Path)} can't be read ({ex.Message}); a new one is made"); }
        }
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, FormattableString.Invariant($"GearTray {now:yyyy-MM-dd HH.mm.ss}.json"));
        SafeFile.Write(path, text, durable: true);
        Prune(folder, Now);
        return path;
    }

    /// <summary>Keeps the newest copy of each of the last days that have one, and the newest others. Only files named the way GearTray names its copies.</summary>
    private static void Prune(string dir, DateTime now)
    {
        var all = List(dir, now);
        var days = all.GroupBy(c => c.Made.Date).Take(KeepDays).Select(d => d.First().Path).ToHashSet();
        var others = all.Where(c => !days.Contains(c.Path)).Take(Keep - days.Count).Select(c => c.Path);
        var keep = days.Concat(others).ToHashSet();
        foreach (var (path, _) in all) if (!keep.Contains(path)) File.Delete(path);
    }

    /// <summary>Whether a settings file has the part about backups at all (one from before 0.27.0 hasn't).</summary>
    public static bool KnowsFolder(string path)
    {
        try { return JsonNode.Parse(File.ReadAllText(path)) is JsonObject root && root.ContainsKey(nameof(AppSettings.Backup)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Brings the second folder up to date: the newest copy, if it isn't there. With the user's normal rights. Throws when
    /// the folder isn't there or can't be written to (a drive that's unplugged): it isn't made anew, since that could be on
    /// the wrong drive.
    /// </summary>
    public void CopyTo(string second)
    {
        if (List() is not [var newest, ..]) return;
        var now = Now;
        string text = File.ReadAllText(newest.Path); // GearTray's own folder, with GearTray's rights
        AsUser.Run(() =>
        {
            if (!Directory.Exists(second)) throw new DirectoryNotFoundException($"{second} isn't there");
            string target = Path.Combine(second, Path.GetFileName(newest.Path));
            if (!File.Exists(target)) SafeFile.Write(target, text, durable: true, shared: true);
            Prune(second, now);
        });
    }
}
