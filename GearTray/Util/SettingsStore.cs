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
        try
        {
            var settings = File.Exists(FilePath) ? JsonSerializer.Deserialize<T>(File.ReadAllText(FilePath), Options) : null;
            if (settings is not null) SettingsRepair.Run(settings); // in memory only
            return settings;
        }
        catch (Exception ex) { Log.Warn("Settings file unreadable: " + ex.Message); return null; }
    }

    /// <summary>Set by Load when the settings file couldn't be read: what was used instead. Null when all was well.</summary>
    public static string? LoadProblem { get; private set; }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>How settings are written: indented, choices by name.</summary>
    internal static JsonSerializerOptions Json => Options;

    public static T Load<T>() where T : new()
    {
        try
        {
            // No file yet: defaults. Settings are never carried over from %APPDATA%\GearTray (see Log.Directory for why
            // an elevated GearTray must not act on a file every program of the user can change).
            if (!File.Exists(FilePath)) return new T();
            var settings = JsonSerializer.Deserialize<T>(ReadPatiently(FilePath), Options) ?? throw new JsonException("the file is empty");
            foreach (var fix in SettingsRepair.Run(settings)) Log.Warn($"Settings: {fix}");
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
                    foreach (var fix in SettingsRepair.Run(backup)) Log.Warn($"Settings: {fix}");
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

    /// <summary>
    /// The file's text, waiting up to 2 s for another program to let go of it (a backup or virus scanner at sign-in): a
    /// file that is only busy mustn't count as broken.
    /// </summary>
    private static string ReadPatiently(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return File.ReadAllText(path); }
            catch (IOException ex) when (attempt < 20 && ex is not (FileNotFoundException or DirectoryNotFoundException)) { Thread.Sleep(100); }
        }
    }

    /// <summary>Renames an unreadable settings file out of the way, so the next save can't overwrite it.</summary>
    private static string SetAside()
    {
        string name = $"settings.unreadable-{DateTime.Now:yyyy-MM-dd-HHmmss}.json";
        for (int i = 2; File.Exists(Path.Combine(Folder, name)); i++) name = $"settings.unreadable-{DateTime.Now:yyyy-MM-dd-HHmmss}-{i}.json";
        try { File.Move(FilePath, Path.Combine(Folder, name)); return name; }
        catch (Exception ex) { Log.Warn("Couldn't set the unreadable settings file aside: " + ex.Message); return "settings.json"; }
    }

    /// <summary>This GearTray is done with its settings file: imported settings are in it, for the next one.</summary>
    public static void Close() => _closed = true;
    private static volatile bool _closed;

    /// <returns>False when it didn't work; the log says why.</returns>
    public static bool Save<T>(T settings)
    {
        if (_closed) return false;
        try
        {
            Directory.CreateDirectory(Folder);
            SafeFile.Write(FilePath, JsonSerializer.Serialize(settings, Options), durable: true);
            return true;
        }
        catch (Exception ex) { Log.Error("Could not save settings", ex); return false; }
    }

    /// <summary>
    /// Export: the settings into a file of the user's own, the same JSON as settings.json (so a copy of settings.json
    /// imports too). Throws when it can't be written: the user picked the place and is told.
    /// </summary>
    public static void Export<T>(T settings, string path) => SafeFile.Write(path, ToJson(settings), durable: true, shared: true);

    /// <summary>The settings as settings.json has them.</summary>
    public static string ToJson<T>(T settings) => JsonSerializer.Serialize(settings, Options);

    /// <summary>
    /// Import: the settings in a file the user picked. Any JSON object would read as settings (what it lacks taking
    /// the defaults), so a file must have at least one of the settings' own top-level names: picking some other JSON
    /// file by mistake mustn't replace everything with the defaults. Throws, with a message for the user, otherwise.
    /// Values that can't be used are put right (see SettingsRepair).
    /// </summary>
    public static T Import<T>(string path) where T : class => Import<T>(path, out _);

    /// <param name="fixes">What had to be put right.</param>
    public static T Import<T>(string path, out List<SettingFix> fixes) where T : class
    {
        string text = File.ReadAllText(path);
        var known = typeof(T).GetProperties().Select(p => p.Name).ToHashSet(StringComparer.Ordinal); // spelled exactly: that's how they're read
        using (var doc = JsonDocument.Parse(text))
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.EnumerateObject().Any(p => known.Contains(p.Name)))
                throw new InvalidDataException("It isn't a GearTray settings file.");
        }
        var settings = JsonSerializer.Deserialize<T>(text, Options) ?? throw new InvalidDataException("It isn't a GearTray settings file.");
        fixes = SettingsRepair.Run(settings);
        return settings;
    }
}
