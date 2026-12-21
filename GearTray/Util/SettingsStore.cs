using System.Text.Json;
using System.Text.Json.Serialization;

namespace GearTray.Util;

/// <summary>
/// Loads and saves a settings object as JSON next to the log (see Log.Directory for where that is). Saves replace the
/// file in one step and wait for the disk, so a crash or power cut can't leave half a file. Each start that reads the
/// file fine keeps a copy (settings.json.bak); if the file can't be read, it's set aside (never overwritten) and that
/// copy is used, and LoadProblem says what happened so the tray can tell the user.
/// </summary>
public static class SettingsStore
{
    private static readonly string RealPath = Path.Combine(Log.Directory, "settings.json");
    public static string FilePath { get; private set; } = RealPath;
    private static string Folder => Path.GetDirectoryName(FilePath)!;
    private static string BackupPath => FilePath + ".bak";

    /// <summary>
    /// Diagnostics (--settings-test): work in another folder, never on the real settings. Null goes back to the real
    /// file, so later commands of the same run (chained with ";;") don't work on the test's copy.
    /// </summary>
    public static void UseFolderForTest(string? dir)
    {
        FilePath = dir is null ? RealPath : Path.Combine(dir, "settings.json");
        LoadProblem = null;
    }

    /// <summary>
    /// The saved settings, or null when there's no file or it can't be read. Unlike Load it changes nothing: no backup
    /// copy, nothing set aside (for the command line, which must leave the installed GearTray's files alone).
    /// </summary>
    public static T? Peek<T>() where T : class
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<T>(File.ReadAllText(FilePath), Options) : null; }
        catch (Exception ex) { Log.Warn("Settings file unreadable: " + ex.Message); return null; }
    }

    /// <summary>Set by Load when the settings file couldn't be read: what was used instead. Null when all was well.</summary>
    public static string? LoadProblem { get; private set; }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static T Load<T>() where T : new()
    {
        try
        {
            // No file yet: defaults. Settings are never carried over from %APPDATA%\GearTray (see Log.Directory for why
            // an elevated GearTray must not act on a file every program of the user can change).
            if (!File.Exists(FilePath)) return new T();
            var settings = JsonSerializer.Deserialize<T>(File.ReadAllText(FilePath), Options) ?? throw new JsonException("the file is empty");
            try { File.Copy(FilePath, BackupPath, overwrite: true); } // the last copy known to be good
            catch (Exception ex) { Log.Warn("Settings backup: " + ex.Message); }
            return settings;
        }
        catch (Exception ex)
        {
            Log.Error("Settings file unreadable", ex);
            string kept = SetAside();
            try
            {
                if (File.Exists(BackupPath) && JsonSerializer.Deserialize<T>(File.ReadAllText(BackupPath), Options) is { } backup)
                {
                    LoadProblem = $"The settings file couldn't be read, so the copy from the last start was used. The unreadable file was kept as {kept}.";
                    Log.Warn(LoadProblem);
                    Save(backup);
                    return backup;
                }
            }
            catch (Exception ex2) { Log.Error("Settings backup unreadable too", ex2); }
            LoadProblem = $"The settings file couldn't be read and there was no usable copy, so GearTray started with its defaults. The unreadable file was kept as {kept}.";
            Log.Warn(LoadProblem);
            return new T();
        }
    }

    /// <summary>Renames an unreadable settings file out of the way, so the next save can't overwrite it.</summary>
    private static string SetAside()
    {
        string name = $"settings.unreadable-{DateTime.Now:yyyy-MM-dd-HHmmss}.json";
        try { File.Move(FilePath, Path.Combine(Folder, name)); return name; }
        catch (Exception ex) { Log.Warn("Couldn't set the unreadable settings file aside: " + ex.Message); return "settings.json"; }
    }

    public static void Save<T>(T settings)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            SafeFile.Write(FilePath, JsonSerializer.Serialize(settings, Options), durable: true);
        }
        catch (Exception ex) { Log.Error("Could not save settings", ex); }
    }

    /// <summary>
    /// Export: the settings into a file of the user's own, the same JSON as settings.json (so a copy of settings.json
    /// imports too). Throws when it can't be written: the user picked the place and is told.
    /// </summary>
    public static void Export<T>(T settings, string path) => SafeFile.Write(path, ToJson(settings), durable: true);

    /// <summary>The settings as settings.json has them.</summary>
    public static string ToJson<T>(T settings) => JsonSerializer.Serialize(settings, Options);

    /// <summary>
    /// Import: the settings in a file the user picked. Any JSON object would read as settings (what it lacks taking
    /// the defaults), so a file must have at least one of the settings' own top-level names: picking some other JSON
    /// file by mistake mustn't replace everything with the defaults. Throws, with a message for the user, otherwise.
    /// </summary>
    public static T Import<T>(string path) where T : class
    {
        string text = File.ReadAllText(path);
        var known = typeof(T).GetProperties().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using (var doc = JsonDocument.Parse(text))
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.EnumerateObject().Any(p => known.Contains(p.Name)))
                throw new InvalidDataException("It isn't a GearTray settings file.");
        }
        return JsonSerializer.Deserialize<T>(text, Options) ?? throw new InvalidDataException("It isn't a GearTray settings file.");
    }
}
