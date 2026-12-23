using System.Globalization;
using Microsoft.Win32;

namespace GearTray.Util;

/// <summary>
/// A program in the Run keys or startup folders, and whether Windows starts it: the switch Task Manager and Windows'
/// Settings have for it. They keep it in "StartupApproved", a value of 12 bytes per program: an odd first byte is off,
/// followed by when it was switched off. Microsoft doesn't document it. The program's own entry is never touched, so
/// switching it on again brings back exactly what was there.
///
/// Tasks, services, drivers and Store apps aren't here: switching those off is another matter (Insights lists new ones).
/// Nor is Windows Security's own icon.
/// </summary>
internal sealed class StartupSwitch : PcSetting
{
    private readonly RegistryHive _hive;
    private readonly string _list, _name;

    public string Program { get; }
    public bool AllUsers => _hive == RegistryHive.LocalMachine;
    /// <summary>Its name in the "starts by itself" events (StartupPrograms), to find it from there.</summary>
    public string EventName { get; }

    private StartupSwitch(RegistryHive hive, string list, string name, string program, string eventName)
        : base($"startup.{(hive == RegistryHive.LocalMachine ? "all" : "you")}.{list}:{name}", $"{Tidy(name)} starts with Windows")
    {
        _hive = hive;
        _list = list;
        _name = name;
        Program = program;
        EventName = eventName;
    }

    /// <summary>A name on one line and not endless: any program can make up its own.</summary>
    private static string Tidy(string name)
    {
        string s = new string([.. (name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name).Select(c => char.IsControl(c) ? ' ' : c)]).Trim();
        return s.Length <= 60 ? s : s[..59] + "…";
    }

    public string Title => $"{Name[..^" starts with Windows".Length]}{(AllUsers ? " (all users)" : "")}";

    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private RegistryKey Root() => RegistryKey.OpenBaseKey(_hive, RegistryView.Registry64);

    public override string Snapshot()
    {
        using var root = Root();
        using var k = root.OpenSubKey(Approved + _list);
        return k?.GetValue(_name) is byte[] { Length: > 0 } b ? Convert.ToHexString(b) : "not there";
    }

    public override string? Read() => ValueOf(Snapshot());

    public override string ValueOf(string snapshot) => snapshot != "not there" && (Convert.FromHexString(snapshot)[0] & 1) == 1 ? "off" : "on";

    /// <summary>As Task Manager writes it: 02 and zeros for on, 03 and the time for off.</summary>
    public override void Write(string value) => Restore(value == "on" ? "020000000000000000000000"
        : "03000000" + Convert.ToHexString(BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc())));

    public override void Restore(string snapshot)
    {
        using var root = Root();
        using var k = root.CreateSubKey(Approved + _list, writable: true);
        if (snapshot == "not there") k.DeleteValue(_name, throwOnMissingValue: false);
        else k.SetValue(_name, Convert.FromHexString(snapshot), RegistryValueKind.Binary);
    }

    /// <summary>The programs there are now, by name.</summary>
    public static List<StartupSwitch> List()
    {
        var list = new List<StartupSwitch>();
        // One that can't be read doesn't take the others along.
        void Part(string what, Action read)
        {
            try { read(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log.Warn($"Startup programs, {what}: {ex.Message}"); }
        }
        string securityIcon = Path.Combine(Environment.SystemDirectory, "SecurityHealthSystray.exe");
        void Run(RegistryHive hive, string path, string approved, string who)
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var k = root.OpenSubKey(path);
            foreach (string name in k?.GetValueNames() ?? [])
                // Windows Security's own icon is left out: only the real one, since any program can call its own file that.
                if (name.Length > 0 && k!.GetValue(name) is string { Length: > 0 } command
                    && !(hive == RegistryHive.LocalMachine && command.Trim('"').Equals(securityIcon, StringComparison.OrdinalIgnoreCase)))
                    list.Add(new(hive, approved, name, StartupPrograms.Program(command), $"Run key entry {name} ({who})"));
        }
        Part("yours", () => Run(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run", "you"));
        Part("all users'", () => Run(RegistryHive.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run", "all users"));
        Part("all users' 32-bit ones", () => Run(RegistryHive.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32", "all users, 32-bit"));
        void Folder(RegistryHive hive, Environment.SpecialFolder where, string who)
        {
            string dir = Environment.GetFolderPath(where);
            // Any program can point your startup folder somewhere else, by a link or a setting: not followed, since with
            // admin rights that could be a folder you may not look into (see StartupPrograms).
            if (hive == RegistryHive.CurrentUser && !dir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\", StringComparison.OrdinalIgnoreCase)) return;
            if (dir.Length == 0 || !Directory.Exists(dir) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return;
            foreach (string path in Directory.EnumerateFiles(dir))
                if (Path.GetFileName(path) is var name && !name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    list.Add(new(hive, "StartupFolder", name, "startup folder", $"startup folder item {name} ({who})"));
        }
        Part("your startup folder", () => Folder(RegistryHive.CurrentUser, Environment.SpecialFolder.Startup, "you"));
        Part("everybody's startup folder", () => Folder(RegistryHive.LocalMachine, Environment.SpecialFolder.CommonStartup, "all users"));
        return [.. list.OrderBy(s => s.Title, StringComparer.Create(CultureInfo.InvariantCulture, ignoreCase: true))];
    }
}
