using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace GearTray.Util;

/// <summary>
/// The rows of the Shortcuts list that are Windows settings rather than key combinations the keyboard hook can
/// swallow: the Xbox button opening the Game Bar, Print Screen opening the Snipping Tool, Bing results in Start
/// search, Alt+Shift and Ctrl+Shift switching the keyboard layout (nothing with one layout, until Windows adds a
/// second), and the accessibility hotkeys (Shift five times for Sticky Keys, holding right Shift for Filter Keys,
/// holding Num Lock for Toggle Keys, left Alt+left Shift+Print Screen for High Contrast, left Alt+left Shift+Num Lock
/// for Mouse Keys); Sticky Keys, Filter Keys and Toggle Keys themselves are kept off too. What each value was before
/// GearTray changed it is kept in windows-shortcuts.json next to the settings, so a row that's no longer blocked (or
/// uninstalling) puts it back as it was.
/// </summary>
internal static unsafe class WindowsShortcutSettings
{
    /// <summary>A registry value under HKCU; Blocked is an int (DWORD) or a string (REG_SZ).</summary>
    private sealed record RegValue(string Key, string Name, object Blocked);

    // Every one of these structures starts with cbSize, then dwFlags, in which 4 is "the hotkey switches it on" and
    // 1 is "it's on". Managed: the flags GearTray clears while blocking and puts back afterwards.
    private const uint ON = 1, HOTKEYACTIVE = 4;
    private sealed record Feature(string Name, uint Get, uint Set, int Size, uint Managed);

    /// <summary>One row's worth (ShortcutEntry.Setting).</summary>
    private sealed record Item(string Id, RegValue[] Values, Feature? Feature = null, bool LangToggle = false);

    private const string Toggle = @"Keyboard Layout\Toggle"; // "3" = no hotkey
    private static readonly Item[] Items =
    [
        new("xbox", [new(@"Software\Microsoft\GameBar", "UseNexusForGameBarEnabled", 0)]),
        new("printscreen", [new(@"Control Panel\Keyboard", "PrintScreenKeyForSnippingEnabled", 0)]),
        // A policy: only administrators can write it, so it's skipped when GearTray runs without admin rights.
        new("startsearch", [new(@"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1)]),
        new("layout", [new(Toggle, "Language Hotkey", "3"), new(Toggle, "Layout Hotkey", "3"), new(Toggle, "Hotkey", "3")], LangToggle: true),
        new("sticky", [], new("Sticky Keys", 0x3A, 0x3B, 8, ON | HOTKEYACTIVE)),
        new("filter", [], new("Filter Keys", 0x32, 0x33, 24, ON | HOTKEYACTIVE)),
        new("toggle", [], new("Toggle Keys", 0x34, 0x35, 8, ON | HOTKEYACTIVE)),
        new("mousekeys", [], new("Mouse Keys", 0x36, 0x37, 28, HOTKEYACTIVE)),
        new("highcontrast", [], new("High Contrast", 0x42, 0x43, 8 + IntPtr.Size, HOTKEYACTIVE)),
    ];
    private const uint SPI_SETLANGTOGGLE = 0x5B, SPIF_UPDATEINIFILE = 1, SPIF_SENDCHANGE = 2;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint action, uint param, byte* data, uint winIni);

    private static readonly object Gate = new();
    private static string SavedFile => Path.Combine(Log.Directory, "windows-shortcuts.json");

    /// <summary>
    /// Each setting off where <paramref name="off"/> says so (its value noted first), the others back as they were
    /// if GearTray had changed them. Cheap when nothing changes (a few registry reads), so it runs at every start.
    /// May broadcast a setting change to every window, so not on the UI thread.
    /// </summary>
    public static void Apply(Func<string, bool> off)
    {
        lock (Gate)
        {
            // A file that's there but can't be read holds the originals: going on would note the values GearTray already
            // changed as the originals and save them over it. Leave everything as it is until it can be read.
            if (!Load(out var saved))
            {
                Log.Warn("Windows shortcut settings left as they are: windows-shortcuts.json couldn't be read");
                return;
            }
            int before = saved.Count;
            foreach (var item in Items.Where(i => off(i.Id)))
            {
                foreach (var v in item.Values) saved.TryAdd(Id(v), ReadReg(v));
                if (item.Feature is { } f && GetFlags(f) is uint flags) saved.TryAdd(Id(f), flags.ToString());
            }
            if (saved.Count != before) Save(saved); // before anything is changed

            var changedOff = new List<string>();
            var changedBack = new List<string>();
            bool savedChanged = false;
            foreach (var item in Items)
            {
                bool block = off(item.Id), changed = false;
                foreach (var v in item.Values)
                {
                    string id = Id(v);
                    if (block)
                    {
                        string blocked = Text(v.Blocked);
                        if (ReadReg(v) != blocked && WriteReg(v, blocked)) changed = true;
                    }
                    else if (saved.TryGetValue(id, out string? original))
                    {
                        bool already = ReadReg(v) == original;
                        if (!already && !WriteReg(v, original)) continue; // stays noted: tried again at the next start
                        saved.Remove(id);
                        savedChanged = true;
                        changed |= !already;
                    }
                }
                if (item.Feature is { } f && GetFlags(f) is uint flags)
                {
                    string id = Id(f);
                    if (block)
                    {
                        if ((flags & f.Managed) != 0 && SetFlags(f, flags & ~f.Managed)) changed = true;
                    }
                    else if (saved.TryGetValue(id, out string? text) && uint.TryParse(text, out uint original))
                    {
                        uint back = (flags & ~f.Managed) | (original & f.Managed);
                        if (back == flags || SetFlags(f, back)) { saved.Remove(id); savedChanged = true; changed |= back != flags; }
                    }
                }
                if (item.LangToggle && changed) ReloadLangToggle();
                if (changed) (block ? changedOff : changedBack).Add(item.Id);
            }
            if (savedChanged)
            {
                if (saved.Count > 0) Save(saved);
                else
                {
                    try { File.Delete(SavedFile); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("windows-shortcuts.json: " + ex.Message); }
                }
            }
            if (changedOff.Count > 0) Log.Info("Windows shortcut settings off: " + string.Join(", ", changedOff));
            if (changedBack.Count > 0) Log.Info("Windows shortcut settings back as they were: " + string.Join(", ", changedBack));
        }
    }

    private static string Id(RegValue v) => $@"HKCU\{v.Key}\{v.Name}";
    private static string Id(Feature f) => "spi:" + f.Name;
    private static string Text(object value) => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!;

    /// <summary>Windows reads the layout hotkeys from the registry only when asked to.</summary>
    private static void ReloadLangToggle()
    {
        if (!SystemParametersInfoW(SPI_SETLANGTOGGLE, 0, null, SPIF_SENDCHANGE))
            Log.Warn($"Windows shortcuts: the layout hotkeys change after the next sign-in (error {Marshal.GetLastWin32Error()})");
    }

    /// <summary>The value as text (a DWORD as its number), or null when it isn't there.</summary>
    private static string? ReadReg(RegValue v)
    {
        using var key = Registry.CurrentUser.OpenSubKey(v.Key);
        return key?.GetValue(v.Name) is { } value ? Text(value) : null;
    }

    /// <summary>Sets the value (of the kind Blocked has), or deletes it for null (it wasn't there before).</summary>
    private static bool WriteReg(RegValue v, string? value)
    {
        try
        {
            if (value is not null)
            {
                using var key = Registry.CurrentUser.CreateSubKey(v.Key, writable: true);
                if (v.Blocked is int) key.SetValue(v.Name, int.Parse(value, System.Globalization.CultureInfo.InvariantCulture), RegistryValueKind.DWord);
                else key.SetValue(v.Name, value, RegistryValueKind.String);
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(v.Key, writable: true);
                key?.DeleteValue(v.Name, throwOnMissingValue: false);
            }
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or FormatException)
        {
            Log.Warn($"Windows shortcuts: couldn't change {v.Name} ({ex.Message})");
            return false;
        }
    }

    private static uint? GetFlags(Feature f)
    {
        byte* data = stackalloc byte[32];
        new Span<byte>(data, 32).Clear();
        *(uint*)data = (uint)f.Size;
        return SystemParametersInfoW(f.Get, (uint)f.Size, data, 0) ? *(uint*)(data + 4) : null;
    }

    private static bool SetFlags(Feature f, uint flags)
    {
        byte* data = stackalloc byte[32];
        new Span<byte>(data, 32).Clear();
        *(uint*)data = (uint)f.Size;
        if (!SystemParametersInfoW(f.Get, (uint)f.Size, data, 0)) return false; // the rest of the structure stays as it is
        *(uint*)(data + 4) = flags;
        if (SystemParametersInfoW(f.Set, (uint)f.Size, data, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE)) return true;
        Log.Warn($"Windows shortcuts: couldn't change {f.Name} (error {Marshal.GetLastWin32Error()})");
        return false;
    }

    /// <summary>The originals noted so far: empty when there's no file. False when the file is there but can't be read.</summary>
    private static bool Load(out Dictionary<string, string?> saved)
    {
        saved = [];
        try
        {
            if (!File.Exists(SavedFile)) return true;
            if (JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(SavedFile)) is not { } read)
            {
                Log.Warn("windows-shortcuts.json: holds no settings (null)");
                return false;
            }
            saved = read;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warn("windows-shortcuts.json: " + ex.Message);
            return false;
        }
    }

    private static void Save(Dictionary<string, string?> saved)
    {
        Directory.CreateDirectory(Log.Directory);
        SafeFile.Write(SavedFile, JsonSerializer.Serialize(saved, new JsonSerializerOptions { WriteIndented = true }), durable: true);
    }
}
