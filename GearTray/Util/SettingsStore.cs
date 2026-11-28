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
    public static string FilePath { get; private set; } = Path.Combine(Log.Directory, "settings.json");
    private static string Folder => Path.GetDirectoryName(FilePath)!;
    private static string BackupPath => FilePath + ".bak";

    /// <summary>Diagnostics (--settings-test): work in another folder, never on the real settings.</summary>
    public static void UseFolderForTest(string dir)
    {
        FilePath = Path.Combine(dir, "settings.json");
        LoadProblem = null;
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
            if (!File.Exists(FilePath)) return ImportFromUserFolder<T>() ?? new T();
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

    /// <summary>
    /// First start with admin rights since 0.7.0: carry over the settings kept in %APPDATA%\GearTray until then.
    /// They're read into the settings type and written out again, so only GearTray's own settings come along.
    /// </summary>
    private static T? ImportFromUserFolder<T>() where T : new()
    {
        string old = Path.Combine(Log.UserDirectory, "settings.json");
        if (string.Equals(Folder, Log.UserDirectory, StringComparison.OrdinalIgnoreCase) || !File.Exists(old)) return default;
        if (new FileInfo(old).Length > 1_000_000) { Log.Warn($"Not importing {old}: too big for a settings file"); return default; }
        try
        {
            var settings = JsonSerializer.Deserialize<T>(File.ReadAllText(old), Options);
            if (settings is null) return default;
            Save(settings);
            Log.Info($"Settings imported from {old}");
            return settings;
        }
        catch (Exception ex) { Log.Error($"Couldn't import {old}", ex); return default; }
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
}
