using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using GearTray.Input;
using Microsoft.Win32;

namespace GearTray.Util;

/// <summary>
/// The games installed on this PC, from the stores' own notes: Steam's app manifests, Epic's manifests, GOG's registry
/// entries, the Xbox app's MicrosoftGame.config, and Windows' list of games for the rest. Only reads. Other programs can
/// change these files, and GearTray may have admin rights: so nothing in them is ever run or written to, they're read only
/// from this PC's own drives and up to a size, and what's taken is a name, a folder to compare with, and a number.
/// </summary>
internal static class InstalledGames
{
    private const int MaxFile = 1 << 20;

    public static List<HdrGame> Scan()
    {
        var games = new List<HdrGame>();
        void Try(string store, Func<IEnumerable<HdrGame>> read)
        {
            try
            {
                foreach (var g in read())
                    if (!GameDetector.IsNoGame(g.Folder + "\\", []) && !games.Any(x => x.Folder.Equals(g.Folder, StringComparison.OrdinalIgnoreCase))) games.Add(g);
            }
            catch (Exception ex) { Log.Warn($"Looking for {store} games: {ex.Message}"); }
        }
        Try("Steam", () => Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam") is { } k ? Using(k, () => Steam(k.GetValue("InstallPath") as string ?? "")) : []);
        Try("Epic", () => Epic(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests")));
        Try("GOG", () => Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games") is { } k ? Using(k, () => Gog(k)) : []);
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed)) Try("Xbox", () => Xbox(Path.Combine(drive.Name, "XboxGames")));
        try
        {
            foreach (string exe in GameDetector.WindowsGames())
                if (OnThisPc(exe) && !GameDetector.IsNoGame(exe, []) && !games.Any(g => Has(g, exe)) && File.Exists(exe)) games.Add(FromExe(exe));
        }
        catch (Exception ex) { Log.Warn("Looking for games in Windows' list: " + ex.Message); }
        return games;

        static List<HdrGame> Using(RegistryKey key, Func<IEnumerable<HdrGame>> read) { using (key) return [.. read()]; }
    }

    /// <summary>Whether this program belongs to the game.</summary>
    public static bool Has(HdrGame game, string exe) => game.Folder.Length > 0
        ? exe.Length > game.Folder.Length && exe[game.Folder.Length] == '\\' && exe.StartsWith(game.Folder, StringComparison.OrdinalIgnoreCase)
        : exe.Equals(game.Exe, StringComparison.OrdinalIgnoreCase);

    public static bool IsThere(HdrGame game) => game.Folder.Length > 0 ? Directory.Exists(game.Folder) : File.Exists(game.Exe);

    /// <summary>A game known only by its running program: by its folder if it's in a store's library.</summary>
    public static HdrGame FromExe(string exe)
    {
        string? folder = GameDetector.LibraryGameFolder(exe);
        return new HdrGame { Key = KeyOf(folder ?? exe), Name = GameDetector.DisplayName(exe), Folder = folder ?? "", Exe = folder is null ? exe : "" };
    }

    /// <summary>
    /// What a game's folder also holds and runs, but isn't it: such a program doesn't start HDR, nor keep it on once the game has
    /// ended.
    /// </summary>
    public static bool IsHelper(string exe) => Helper.IsMatch(Path.GetFileName(exe));
    private static readonly Regex Helper = new("crash|^unins|redist|^dxsetup|^vc_|^easyanticheat|^beservice", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string KeyOf(string path) => "path:" + path.ToLowerInvariant();

    /// <summary>A full path on one of this PC's drives: a network path could make GearTray sign in to another PC.</summary>
    internal static bool OnThisPc(string path) => Regex.IsMatch(path, @"^[A-Za-z]:\\[^:*?""<>|]*$") && !path.Split('\\').Contains("..");

    private static string ReadSmall(string file) =>
        new FileInfo(file).Length <= MaxFile ? File.ReadAllText(file) : throw new InvalidDataException($"{Path.GetFileName(file)} is too large");

    private static string Clean(string name, string otherwise)
    {
        name = new string([.. name.Where(c => !char.IsControl(c))]).Trim();
        return name.Length == 0 ? otherwise : name.Length > 100 ? name[..100] : name;
    }

    private static HdrGame? Make(string name, string folder, int? steam = null, string? store = null)
    {
        folder = folder.Replace('/', '\\').TrimEnd('\\');
        if (!OnThisPc(folder) || folder.Length < 4 || !Directory.Exists(folder)) return null;
        return new HdrGame { Key = steam is int id ? FormattableString.Invariant($"steam:{id}") : KeyOf(folder), Name = Clean(name, Path.GetFileName(folder)), Folder = folder, Steam = steam, Store = store };
    }

    // ---------- the stores ----------

    /// <summary>Steam's text format: "key" "value", with \\ for \.</summary>
    internal static string? Value(string vdf, string key) => Values(vdf, key).FirstOrDefault();
    internal static IEnumerable<string> Values(string vdf, string key) =>
        Regex.Matches(vdf, $@"""{key}""\s+""((?:[^""\\]|\\.)*)""", RegexOptions.IgnoreCase).Select(m => Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1"));

    internal static IEnumerable<HdrGame> Steam(string installed)
    {
        if (!OnThisPc(installed) || !Directory.Exists(installed)) yield break;
        string list = Path.Combine(installed, @"steamapps\libraryfolders.vdf");
        var libraries = (File.Exists(list) ? Values(ReadSmall(list), "path") : []).Append(installed).Select(p => p.TrimEnd('\\')).Where(OnThisPc).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string library in libraries)
        {
            string apps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (string file in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                string text;
                try { text = ReadSmall(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { continue; } // Steam is writing it: next time
                if (!int.TryParse(Value(text, "appid"), NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id == 228980 /* Steamworks Common Redistributables */
                    || Value(text, "installdir") is not { Length: > 0 } folder || folder.IndexOfAny(['\\', '/', ':']) >= 0) continue;
                if (Make(Value(text, "name") ?? "", Path.Combine(apps, "common", folder), steam: id) is { } game) yield return game;
            }
        }
    }

    internal static IEnumerable<HdrGame> Epic(string manifests)
    {
        if (!Directory.Exists(manifests)) yield break;
        foreach (string file in Directory.EnumerateFiles(manifests, "*.item"))
        {
            HdrGame? game = null;
            try
            {
                using var doc = JsonDocument.Parse(ReadSmall(file));
                string Text(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                // An add-on has a manifest of its own that names its game.
                if (Text("MainGameAppName") is { Length: > 0 } main && main != Text("AppName")) continue;
                game = Make(Text("DisplayName"), Text("InstallLocation"));
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException or InvalidDataException) { }
            if (game is not null) yield return game;
        }
    }

    private static IEnumerable<HdrGame> Gog(RegistryKey games)
    {
        foreach (string id in games.GetSubKeyNames())
        {
            using var k = games.OpenSubKey(id);
            if (k?.GetValue("path") is not string folder || k.GetValue("dependsOn") is string { Length: > 0 }) continue; // an add-on
            if (Make(k.GetValue("gameName") as string ?? "", folder) is { } game) yield return game;
        }
    }

    internal static IEnumerable<HdrGame> Xbox(string library)
    {
        if (!Directory.Exists(library)) yield break;
        foreach (string folder in Directory.EnumerateDirectories(library))
        {
            string config = Path.Combine(folder, @"Content\MicrosoftGame.config");
            HdrGame? game = null;
            try
            {
                if (!File.Exists(config)) continue;
                var (name, store) = XboxConfig(ReadSmall(config));
                game = Make(name, folder, store: store);
            }
            catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException or InvalidDataException) { game = Make("", folder); }
            if (game is not null) yield return game;
        }
    }

    internal static (string Name, string? Store) XboxConfig(string xml)
    {
        string name = "";
        string? store = null;
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (reader.LocalName == "ShellVisuals" && reader.GetAttribute("DefaultDisplayName") is { } shown && !shown.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) name = shown;
            else if (reader.LocalName == "StoreId" && !reader.IsEmptyElement && reader.Read() && reader.NodeType == XmlNodeType.Text
                     && Regex.IsMatch(reader.Value.Trim(), "^[A-Za-z0-9]{12}$")) store = reader.Value.Trim().ToUpperInvariant();
        }
        return (name, store);
    }
}
