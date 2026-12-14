using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace GearTray.Util;

/// <summary>
/// The programs set to start by themselves: Run and RunOnce keys (the machine's and every account's), startup folders,
/// the logon shell, scheduled tasks (disabled ones too: Windows switches its own on and off) and services and drivers
/// that aren't disabled (manual ones too: Windows moves some between manual and automatic). That is how most
/// software (and most malware) keeps itself running. The history's hourly upkeep compares the list with the last one
/// (kept in startup.json) and writes "startup" events for what is new or gone. Each entry is its place and name and
/// the program's path, never its arguments, except for script hosts (powershell.exe, rundll32.exe…) where the
/// arguments are what actually runs. Version and hash parts of names and paths are ignored when comparing, so a
/// driver or Defender update isn't "new". A part that can't be read (the task folder needs admin rights) is skipped and
/// its old list kept, so nothing shows up as new just because it was readable this time.
/// </summary>
public static class StartupPrograms
{
    public sealed record Entry(string Kind, string Name, string Program);

    /// <summary>More new entries than this in one go (a big install) are counted, not listed one by one.</summary>
    public const int MaxListed = 30;

    private sealed class Saved
    {
        public Dictionary<string, List<Entry>> Parts { get; set; } = [];
    }

    /// <summary>
    /// Reads the list now, compares it with the one in file and saves the new one; calls write(now, "startup", text) for
    /// each change. The first time it writes a single line with the counts.
    /// </summary>
    /// <param name="onAdded">Also called with each new entry and its event text (for notifications).</param>
    public static void Check(string file, Action<DateTime, string, string> write, Action<Entry, string>? onAdded = null)
    {
        Saved? old = null;
        try { if (File.Exists(file)) old = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)); }
        catch (Exception ex) { Log.Warn("startup.json: " + ex.Message); }
        var now = Read();
        var saved = new Saved();
        var added = new List<Entry>();
        var removed = new List<Entry>();
        foreach (var (part, entries) in now)
        {
            var before = old?.Parts.GetValueOrDefault(part);
            if (entries is null) { if (before is not null) saved.Parts[part] = before; continue; } // unreadable now: keep the old list
            saved.Parts[part] = entries;
            if (before is null) continue; // never read before: this is its first list
            added.AddRange(Extra(entries, before));
            removed.AddRange(Extra(before, entries));
        }
        var time = DateTime.Now;
        if (old is null)
        {
            var counts = saved.Parts.Values.SelectMany(x => x).GroupBy(e => e.Kind).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {Plural(g.Key)}");
            write(time, "startup", $"Programs that start by themselves, listed for the first time: {string.Join(", ", counts)}. New ones are noted from now on");
        }
        else
        {
            foreach (var e in added.Take(MaxListed))
            {
                string text = Cut($"Starts by itself now: the {e.Kind} {e.Name}: {e.Program}");
                write(time, "startup", text);
                onAdded?.Invoke(e, text);
            }
            if (added.Count > MaxListed) write(time, "startup", $"…and {added.Count - MaxListed} more new ones that start by themselves (a big install or update?)");
            foreach (var e in removed.Take(MaxListed)) write(time, "startup", Cut($"No longer starts by itself: the {e.Kind} {e.Name}"));
            if (removed.Count > MaxListed) write(time, "startup", $"…and {removed.Count - MaxListed} more no longer start by themselves");
        }
        try { SafeFile.Write(file, JsonSerializer.Serialize(saved)); }
        catch (Exception ex) { Log.Warn("startup.json: " + ex.Message); }
    }

    private static string Plural(string kind) => kind switch
    {
        "service" => "services",
        "driver" => "drivers",
        "scheduled task" => "scheduled tasks",
        "Run key entry" => "Run key entries",
        "startup folder item" => "startup folder items",
        _ => kind + "s",
    };

    private static string Cut(string s) => s.Length <= 400 ? s : s[..399] + "…";

    /// <summary>What's compared: kind, name and program with version numbers, hashes and GUIDs blanked.</summary>
    private static string Key(Entry e) => $"{e.Kind}|{Blank(e.Name)}|{Blank(e.Program)}";

    /// <summary>
    /// The entries of a that b doesn't have, compared by Key and counted (so a second "Updater2" next to "Updater1" is
    /// still new); where a key has more entries in a, the ones not in b exactly are the new ones.
    /// </summary>
    public static List<Entry> Extra(List<Entry> a, List<Entry> b)
    {
        var counts = b.GroupBy(Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var exact = b.Select(e => $"{e.Kind}|{e.Name}|{e.Program}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var extra = new List<Entry>();
        foreach (var g in a.GroupBy(Key, StringComparer.OrdinalIgnoreCase))
        {
            int more = g.Count() - counts.GetValueOrDefault(g.Key);
            if (more <= 0) continue;
            var picked = g.Where(e => !exact.Contains($"{e.Kind}|{e.Name}|{e.Program}")).Take(more).ToList();
            extra.AddRange(picked.Concat(g.Except(picked)).Take(more));
        }
        return extra;
    }

    private static readonly Regex Varying = new(@"\{?[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\}?|[0-9a-f]{12,}|\d+", RegexOptions.IgnoreCase);
    private static string Blank(string s) => Varying.Replace(s, "#");

    /// <summary>Every part's entries; null for a part that couldn't be read.</summary>
    public static Dictionary<string, List<Entry>?> Read()
    {
        var parts = new Dictionary<string, List<Entry>?>();
        void Part(string name, Func<List<Entry>> read)
        {
            try { parts[name] = read(); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                parts[name] = null;
                Log.Info($"Startup programs ({name}): can't read now ({ex.GetType().Name})");
            }
            catch (Exception ex) { parts[name] = null; Log.Warn($"Startup programs ({name}): {ex.Message}"); }
        }
        // A part's name changes when what it covers does: its next list is then a quiet first one, not a flood of "new".
        Part("run", RunKeys);
        Part("folders", StartupFolders);
        Part("tasks2", Tasks);
        Part("services2", Services);
        return parts;
    }

    private static string? _me;

    private static List<Entry> RunKeys()
    {
        var list = new List<Entry>();
        void Key(RegistryKey root, string path, string where)
        {
            using var k = root.OpenSubKey(path);
            if (k is null) return;
            foreach (string v in k.GetValueNames())
                if (k.GetValue(v) is string cmd && cmd.Length > 0) list.Add(new("Run key entry", $"{v} ({where})", Program(cmd)));
        }
        foreach (var (path, suffix) in new[] { (@"Software\Microsoft\Windows\CurrentVersion\Run", ""), (@"Software\Microsoft\Windows\CurrentVersion\RunOnce", ", once"),
                                               (@"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", ", 32-bit"), (@"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce", ", 32-bit, once") })
            Key(Registry.LocalMachine, path, "all users" + suffix);
        _me ??= WindowsIdentity.GetCurrent().User?.Value;
        foreach (string sid in Registry.Users.GetSubKeyNames())
        {
            if (sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase) || sid == ".DEFAULT") continue;
            try
            {
                using var hive = Registry.Users.OpenSubKey(sid);
                if (hive is null) continue;
                string who = sid == _me ? "you" : sid is "S-1-5-18" or "S-1-5-19" or "S-1-5-20" ? "a system account" : "another account";
                Key(hive, @"Software\Microsoft\Windows\CurrentVersion\Run", who);
                Key(hive, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", who + ", once");
            }
            catch (System.Security.SecurityException) { } // a system account's keys, without admin rights
        }
        // The logon shell and what runs at sign-in before it (replacing these is an old trick).
        using (var w = Registry.LocalMachine.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Winlogon"))
            foreach (string v in new[] { "Shell", "Userinit" })
                if (w?.GetValue(v) is string cmd && cmd.Length > 0) list.Add(new("logon setting", v, Clean(cmd.Trim().TrimEnd(','))));
        return list;
    }

    private static List<Entry> StartupFolders()
    {
        var list = new List<Entry>();
        void Folder(string dir, string where)
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir))
                if (!Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    list.Add(new("startup folder item", $"{Path.GetFileName(f)} ({where})", Clean(f)));
        }
        Folder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "all users");
        string mine = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        Folder(mine, "you");
        string users = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? @"C:\Users";
        foreach (var profile in Directory.EnumerateDirectories(users))
        {
            string dir = Path.Combine(profile, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup");
            if (!dir.Equals(mine, StringComparison.OrdinalIgnoreCase))
                try { Folder(dir, "another account"); } catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    private static List<Entry> Tasks()
    {
        var list = new List<Entry>();
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Tasks");
        Directory.GetFiles(root); // throws when the folder can't be read (no admin rights): the whole part is skipped
        foreach (var file in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            XElement x;
            try { x = XElement.Load(file); }
            catch (Exception) { continue; }
            XNamespace ns = x.Name.Namespace;
            string name = Clean(file[root.Length..]);
            var actions = x.Element(ns + "Actions");
            var programs = new List<string>();
            foreach (var exec in actions?.Elements(ns + "Exec") ?? [])
            {
                string cmd = ((string?)exec.Element(ns + "Command") ?? "").Trim();
                string args = ((string?)exec.Element(ns + "Arguments") ?? "").Trim();
                if (cmd.Length > 0) programs.Add(Program(cmd.Contains(' ') && !cmd.StartsWith('"') ? $"\"{cmd}\" {args}" : $"{cmd} {args}"));
            }
            foreach (var com in actions?.Elements(ns + "ComHandler") ?? [])
                programs.Add($"COM handler {(string?)com.Element(ns + "ClassId")}");
            if (programs.Count == 0) continue;
            list.Add(new("scheduled task", name, string.Join("; ", programs)));
        }
        return list;
    }

    private static List<Entry> Services()
    {
        var list = new List<Entry>();
        using var all = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        if (all is null) return list;
        foreach (string name in all.GetSubKeyNames())
        {
            using var k = all.OpenSubKey(name);
            if (k?.GetValue("Start") is not int start || start > 3) continue; // not disabled
            if (k.GetValue("Type") is not int type || (type & 0x80) != 0) continue; // per-user copies come and go with each sign-in
            string image = k.GetValue("ImagePath", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
            using var p = k.OpenSubKey("Parameters");
            string? dll = p?.GetValue("ServiceDll", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            string program = dll is { Length: > 0 } ? $"{Program(image)} hosting {Clean(dll)}" : image.Length > 0 ? Program(image) : "(no program)";
            list.Add(new((type & 0x3) != 0 ? "driver" : "service", name, program));
        }
        return list;
    }

    /// <summary>Programs whose arguments say what really runs, so those are kept.</summary>
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "powershell.exe", "pwsh.exe", "cmd.exe", "rundll32.exe", "regsvr32.exe", "wscript.exe", "cscript.exe", "mshta.exe",
        "msiexec.exe", "conhost.exe", "schtasks.exe", "bitsadmin.exe", "certutil.exe", "wmic.exe", "forfiles.exe",
        "msbuild.exe", "installutil.exe", "regasm.exe", "regsvcs.exe", "bash.exe", "wsl.exe", "python.exe", "pythonw.exe",
        "node.exe", "java.exe", "javaw.exe",
    };

    /// <summary>
    /// Worth a notification: anything but Windows' own programs (a script host counts even from the Windows folder, and
    /// so does its Temp folder), any change to the logon shell, and any new kernel driver except a device's driver from
    /// the driver store. Windows' own programs come and go with its updates.
    /// </summary>
    public static bool IsNotable(Entry e)
    {
        if (e.Kind == "logon setting") return true;
        // A new kernel driver always, unless it's a device's driver from Windows' driver store (new hardware).
        if (e.Kind == "driver") return !e.Program.Contains(@"\DriverStore\", StringComparison.OrdinalIgnoreCase);
        // A task can run several programs ("; "), a shared service host runs a DLL (" hosting "): any of them counts.
        return e.Program.Split([" hosting ", "; "], StringSplitOptions.RemoveEmptyEntries).Any(NotWindows);

        static bool NotWindows(string part)
        {
            string p = part.Trim();
            if (p.StartsWith("COM handler", StringComparison.Ordinal)) return false;
            string first = p.StartsWith('"') ? p[1..(p.IndexOf('"', 1) is int q and > 0 ? q : p.Length)] : p.Split(' ')[0];
            if (Hosts.Contains(Path.GetFileName(first))) return true;
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            bool inWindows = new[] { "%SystemRoot%", "%windir%", @"\SystemRoot", @"System32\", @"\??\" + windows, windows }
                .Any(w => p.TrimStart('"').StartsWith(w, StringComparison.OrdinalIgnoreCase));
            return !inWindows || p.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>A command's program (without its arguments), unless it's a script host: then the whole command.</summary>
    public static string Program(string command)
    {
        string c = command.Trim();
        string exe;
        if (c.StartsWith('"'))
        {
            int end = c.IndexOf('"', 1);
            exe = end < 0 ? c[1..] : c[1..end];
        }
        else
        {
            var m = Regex.Match(c, @"^.*?\.(exe|com|bat|cmd|sys|dll|scr|ps1|vbs|js|lnk)\b", RegexOptions.IgnoreCase);
            exe = m.Success ? m.Value : c.Split(' ')[0];
        }
        return Clean(Hosts.Contains(Path.GetFileName(exe)) ? c : exe);
    }

    private static readonly Regex Sid = new(@"S-1-5-21-[\d-]+");

    /// <summary>The user's own folder as %USERPROFILE%, account ids shortened.</summary>
    private static string Clean(string s)
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3) s = Regex.Replace(s, Regex.Escape(profile), "%USERPROFILE%", RegexOptions.IgnoreCase);
        return Sid.Replace(s, "S-1-5-21-…");
    }
}
