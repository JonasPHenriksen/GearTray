namespace GearTray.Input;

/// <summary>A key combination: Alt/Ctrl/Shift/Win as flags (RegisterHotKey's MOD_ values), and a virtual key.</summary>
public readonly record struct Hotkey(int Mods, int Vk)
{
    public const int Alt = 1, Ctrl = 2, Shift = 4, Win = 8;

    public override string ToString() =>
        ((Mods & Win) != 0 ? "Win+" : "") + ((Mods & Ctrl) != 0 ? "Ctrl+" : "") + ((Mods & Alt) != 0 ? "Alt+" : "") +
        ((Mods & Shift) != 0 ? "Shift+" : "") + KeyNames.Name(Vk);
}

/// <summary>
/// One row of the Shortcuts list: one of Windows' own shortcuts, a key combination or a setting such as the Xbox
/// button opening the Game Bar.
/// </summary>
/// <param name="Id">Stable name in settings.json.</param>
/// <param name="Combos">The key combinations it covers (Hotkey.Mods may include Win).</param>
/// <param name="Setting">A Windows setting GearTray changes instead of a key it blocks (see WindowsShortcutSettings).</param>
/// <param name="Fixed">Windows handles it before any program can: shown, but can't be blocked.</param>
/// <param name="DefaultOff">Blocked until the user says otherwise.</param>
internal sealed record ShortcutEntry(string Id, string Keys, string What, Hotkey[] Combos, string? Setting = null,
                                     bool Fixed = false, bool DefaultOff = true)
{
    /// <summary>Can be blocked in games only: key combinations can; Windows settings are changed once, for all the time.</summary>
    public bool PerGame => Setting is null && !Fixed;
}

/// <summary>A row as the list shows it, with the user's choice.</summary>
internal sealed record ShortcutRow(ShortcutEntry Entry, Util.ShortcutChoice Choice);

internal static class ShortcutCatalog
{
    // Entries the keyboard hook treats specially (no plain combination stands for them).
    public const string Start = "win.start", Office = "win.office", OtherWin = "win.other", F1Help = "f1.help";

    // First: the rows below are parsed with it, and static fields are set up in the order they're written.
    private static readonly Dictionary<string, int> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Tab"] = 0x09, ["Esc"] = 0x1B, ["Space"] = 0x20, ["Enter"] = 0x0D, ["Back"] = 0x08, ["Del"] = 0x2E, ["Home"] = 0x24,
        ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28, ["PrtScn"] = 0x2C, ["Pause"] = 0x13,
        ["Plus"] = 0xBB, ["Minus"] = 0xBD, ["Comma"] = 0xBC, ["Period"] = 0xBE, ["Semicolon"] = 0xBA, ["Add"] = 0x6B, ["Subtract"] = 0x6D,
    };

    /// <summary>Windows' own shortcuts, in the order the list shows them.</summary>
    public static readonly ShortcutEntry[] Windows =
    [
        new(Start, "Windows key", "Opens Start", []),
        new("ctrl.esc", "Ctrl+Esc", "Opens Start", K("Ctrl+Esc")),
        new("alt.tab", "Alt+Tab", "Switches windows", K("Alt+Tab", "Alt+Shift+Tab"), DefaultOff: false),
        new("ctrl.alt.tab", "Ctrl+Alt+Tab", "Window switcher that stays open", K("Ctrl+Alt+Tab", "Ctrl+Alt+Shift+Tab")),
        new("alt.esc", "Alt+Esc", "Cycles through windows", K("Alt+Esc", "Alt+Shift+Esc")),
        new("alt.f4", "Alt+F4", "Closes the window in front", K("Alt+F4")),
        new("alt.space", "Alt+Space", "Window menu (Copilot's, when it's installed)", K("Alt+Space")),
        new("ctrl.shift.esc", "Ctrl+Shift+Esc", "Task Manager", K("Ctrl+Shift+Esc")),
        new(F1Help, "F1 on desktop / Explorer", "Help: a Bing search in the browser", []),
        new("app.keys", "Mail, Calculator, browser keys", "Open those apps (or an error)",
            [.. AnyMods(0xAA, 0xAB, 0xAC, 0xB4, 0xB5, 0xB6, 0xB7)]),
        new("win.a", "Win+A", "Quick settings", K("Win+A")),
        new("win.b", "Win+B", "Taskbar corner icons", K("Win+B")),
        new("win.c", "Win+C", "Copilot", K("Win+C", "Win+Shift+C")),
        new("win.copilot", "Copilot key", "Copilot (or a Store page when it's missing)", K("Win+Shift+F23")),
        new("win.d", "Win+D", "Shows the desktop", K("Win+D")),
        new("win.e", "Win+E", "File Explorer", K("Win+E")),
        new("win.f", "Win+F", "Feedback Hub", K("Win+F")),
        new("win.g", "Win+G", "Xbox Game Bar", K("Win+G")),
        new("win.gamebar", "Win+Alt+G, R, T, M, Print", "Game Bar: record, screenshot, timer, mic",
            K("Win+Alt+G", "Win+Alt+R", "Win+Alt+T", "Win+Alt+M", "Win+Alt+PrtScn")),
        new("win.alt.b", "Win+Alt+B", "HDR on or off", K("Win+Alt+B")),
        new("win.h", "Win+H", "Voice typing", K("Win+H", "Win+Alt+H")),
        new("win.i", "Win+I", "Settings", K("Win+I")),
        new("win.k", "Win+K", "Cast to a wireless display", K("Win+K")),
        new("win.alt.k", "Win+Alt+K", "Mutes the microphone in calls", K("Win+Alt+K")),
        new("win.l", "Win+L", "Locks the PC (can't be blocked)", K("Win+L"), Fixed: true, DefaultOff: false),
        new("win.m", "Win+M, Win+Shift+M, Win+Home", "Minimizes or restores all windows", K("Win+M", "Win+Shift+M", "Win+Home")),
        new("win.n", "Win+N", "Notifications and calendar", K("Win+N", "Win+Shift+V")),
        new("win.o", "Win+O", "Locks screen rotation", K("Win+O")),
        new("win.p", "Win+P", "Display mode (duplicate, extend …)", K("Win+P")),
        new("win.ctrl.q", "Win+Ctrl+Q", "Quick Assist", K("Win+Ctrl+Q")),
        new("win.s", "Win+S, Win+Q", "Search", K("Win+S", "Win+Q")),
        new("win.r", "Win+R", "Run", K("Win+R")),
        new("win.snip", "Win+Shift+S, Win+Shift+R, Win+Print", "Screenshots and screen recording",
            K("Win+Shift+S", "Win+Shift+R", "Win+PrtScn")),
        new("win.t", "Win+T", "Steps through the taskbar's apps", K("Win+T")),
        new("win.u", "Win+U", "Accessibility settings", K("Win+U")),
        new("win.v", "Win+V", "Clipboard history", K("Win+V")),
        new("win.ctrl.v", "Win+Ctrl+V", "Sound output", K("Win+Ctrl+V")),
        new("win.w", "Win+W", "Widgets", K("Win+W")),
        new("win.x", "Win+X", "Quick Link menu", K("Win+X")),
        new("win.y", "Win+Y", "Mixed reality input", K("Win+Y")),
        new("win.z", "Win+Z", "Snap layouts", K("Win+Z")),
        new("win.emoji", "Win+. , Win+;", "Emoji panel", K("Win+Period", "Win+Semicolon")),
        new("win.comma", "Win+,", "Peeks at the desktop", K("Win+Comma")),
        new("win.pause", "Win+Pause", "System information", K("Win+Pause")),
        new("win.ctrl.f", "Win+Ctrl+F", "Finds PCs on the network", K("Win+Ctrl+F")),
        new("win.digits", "Win+1 … 9 (with Shift, Ctrl, Alt)", "Opens the taskbar's apps by number",
            [.. Enumerable.Range('0', 10).SelectMany(vk => Enumerable.Range(0, 8).Select(m => new Hotkey(m | Hotkey.Win, vk)))]),
        new("win.tab", "Win+Tab", "Task view", K("Win+Tab")),
        new("win.desktops", "Win+Ctrl+D, ←, →, F4", "Virtual desktops", K("Win+Ctrl+D", "Win+Ctrl+Left", "Win+Ctrl+Right", "Win+Ctrl+F4")),
        new("win.arrows", "Win+arrows (with Shift, Alt)", "Snaps, maximizes or moves windows",
            [.. new[] { 0x25, 0x26, 0x27, 0x28 }.SelectMany(vk => new[] { 0, Hotkey.Shift, Hotkey.Alt }.Select(m => new Hotkey(m | Hotkey.Win, vk)))]),
        new("win.space", "Win+Space, Win+Ctrl+Space", "Switches the keyboard layout", K("Win+Space", "Win+Ctrl+Space", "Win+Shift+Space")),
        new("win.magnifier", "Win+Plus, Win+Minus, Win+Esc", "Magnifier",
            K("Win+Plus", "Win+Minus", "Win+Esc", "Win+Add", "Win+Subtract", "Win+Ctrl+M")),
        new("win.narrator", "Win+Ctrl+Enter, Win+Ctrl+N", "Narrator", K("Win+Ctrl+Enter", "Win+Ctrl+N")),
        new("win.ctrl.o", "Win+Ctrl+O", "On-screen keyboard", K("Win+Ctrl+O")),
        new("win.ctrl.c", "Win+Ctrl+C", "Color filters", K("Win+Ctrl+C")),
        new("win.ctrl.l", "Win+Ctrl+L", "Live captions", K("Win+Ctrl+L")),
        new("win.ctrl.s", "Win+Ctrl+S", "Voice access", K("Win+Ctrl+S")),
        new("win.ctrl.shift.b", "Win+Ctrl+Shift+B", "Restarts the graphics driver", K("Win+Ctrl+Shift+B")),
        new("win.alt.d", "Win+Alt+D", "Date and time", K("Win+Alt+D")),
        new("win.f1", "Win+F1", "Help: a Bing search in the browser", K("Win+F1")),
        new(Office, "Office key (Ctrl+Alt+Shift+Win)", "Microsoft 365, Word, Excel, LinkedIn …",
            [.. "WXPOTYDLN".Select(c => new Hotkey(Hotkey.Ctrl | Hotkey.Alt | Hotkey.Shift | Hotkey.Win, c))]),
        new(OtherWin, "Any other Win+key", "Every other Windows key combination", []),
        new("set.xbox", "Xbox button", "Opens the Game Bar", [], Setting: "xbox"),
        new("set.printscreen", "Print Screen", "Opens the Snipping Tool", [], Setting: "printscreen"),
        new("set.startsearch", "Typing in Start", "Shows Bing results", [], Setting: "startsearch"),
        new("set.layout", "Alt+Shift, Ctrl+Shift", "Switch the keyboard layout", [], Setting: "layout"),
        new("set.sticky", "Shift five times", "Sticky Keys (also kept off)", [], Setting: "sticky"),
        new("set.filter", "Hold right Shift 8 s", "Filter Keys (also kept off)", [], Setting: "filter"),
        new("set.toggle", "Hold Num Lock 5 s", "Toggle Keys (also kept off)", [], Setting: "toggle"),
        new("set.highcontrast", "Left Alt+Shift+Print", "High contrast", [], Setting: "highcontrast"),
        new("set.mousekeys", "Left Alt+Shift+Num Lock", "Mouse Keys", [], Setting: "mousekeys"),
        new("ctrl.alt.del", "Ctrl+Alt+Del", "Security screen (can't be blocked)", K("Ctrl+Alt+Del"), Fixed: true, DefaultOff: false),
    ];

    /// <summary>The hook's rules for these rows; blocked: the row's choice for now (Off, or Off in games while gaming).</summary>
    public static ShortcutRules Compile(IReadOnlyCollection<(ShortcutEntry Entry, bool Blocked)> rows)
    {
        bool Blocked(string id) => rows.Any(r => r.Entry.Id == id && r.Blocked);
        var rules = new ShortcutRules
        {
            StartBlocked = Blocked(Start), OfficeBlocked = Blocked(Office), OtherWinBlocked = Blocked(OtherWin), F1HelpBlocked = Blocked(F1Help),
        };
        foreach (var (entry, blocked) in rows)
            if (entry.Setting is null && !entry.Fixed)
                foreach (var h in entry.Combos) rules.Add(h, blocked);
        return rules;
    }

    private static IEnumerable<Hotkey> AnyMods(params int[] vks) => vks.SelectMany(vk => Enumerable.Range(0, 16).Select(m => new Hotkey(m, vk)));

    /// <summary>"Win+Shift+S" → its combination.</summary>
    private static Hotkey[] K(params string[] specs) => [.. specs.Select(Parse)];

    private static Hotkey Parse(string spec)
    {
        int mods = 0, vk = 0;
        foreach (string part in spec.Split('+'))
        {
            switch (part)
            {
                case "Win": mods |= Hotkey.Win; break;
                case "Ctrl": mods |= Hotkey.Ctrl; break;
                case "Alt": mods |= Hotkey.Alt; break;
                case "Shift": mods |= Hotkey.Shift; break;
                default:
                    vk = part.Length == 1 ? char.ToUpperInvariant(part[0])
                        : part[0] == 'F' && int.TryParse(part[1..], out int f) ? 0x6F + f
                        : Names[part];
                    break;
            }
        }
        return new Hotkey(mods, vk);
    }
}
