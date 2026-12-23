using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using GearTray.Devices;
using Microsoft.Win32;

namespace GearTray.Util;

/// <summary>
/// Whether there's newer firmware for the motherboard, the mouse or the controller. GearTray only says so: it downloads
/// nothing and updates nothing. ASUS's support site has a list a program can read (what its own download pages show),
/// asked once a week with the public name of the board and of the mouse, nothing else. Only a version number and a date
/// are taken from the answer. What each can say differs:
/// the BIOS names its version, so it's compared; the mouse's version isn't documented, so only a newer package than the
/// last one seen is news; Microsoft has no list, but the Xbox One S controller got firmware 5 in 2021, so an older one is
/// known to be old. Razer's page wants a person, and SteelSeries and Wacom name no versions a program could compare, so for
/// those the user is told to look, with a button to the page and a reminder twice a year.
/// </summary>
internal static class FirmwareCheck
{
    private const string Url = "https://rog.asus.com/support/webapi/product/GetPDBIOS?website=global&model={0}&cpu={0}";
    public const string ControllerPage = "https://support.xbox.com/en-US/help/hardware-network/controller/update-xbox-wireless-controller";
    /// <summary>Where a person can look for the devices GearTray can't check.</summary>
    public const string KeyboardPage = "https://mysupport.razer.com/app/answers/detail/a_id/1736", HeadsetPage = "https://steelseries.com/gg",
        TabletPage = "https://www.wacom.com/en-us/support/product-support/drivers";
    public const int Days = 7, ReminderDays = 182;
    /// <summary>How long Insights keeps a notice at the top.</summary>
    public const int NewsDays = 30;

    /// <summary>The mice whose firmware ASUS lists, and the product's name there (looked up 2026-12-23).</summary>
    private static readonly Dictionary<string, string> Mice = new()
    {
        ["ROG Harpe Ace Aim Lab Edition"] = "ROG HARPE ACE AIM LAB EDITION",
        ["ROG Gladius III Aimpoint"] = "ROG GLADIUS III WIRELESS AIMPOINT",
        ["ROG Keris Wireless Aimpoint"] = "ROG KERIS WIRELESS AIMPOINT",
    };

    public sealed record Package(string Version, DateTime? Released);

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        // The longest answer is some 60 KB. No redirects: the answer comes from this address or not at all. No cookies are
        // kept and GearTray doesn't name itself, so one question doesn't lead to the next.
        return new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1 << 20 };
    }

    /// <summary>The motherboard's name and BIOS version as Windows has them, or null when it isn't one of ASUS's.</summary>
    public static (string Board, string Bios)? Motherboard()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        return Asus(k?.GetValue("BaseBoardManufacturer") as string, k?.GetValue("BaseBoardProduct") as string, k?.GetValue("BIOSVersion") as string);
    }

    internal static (string Board, string Bios)? Asus(string? maker, string? board, string? bios) =>
        maker?.StartsWith("ASUS", StringComparison.OrdinalIgnoreCase) == true && board?.Trim() is { Length: > 0 and <= 80 } name && Regex.IsMatch(name, @"^[A-Za-z0-9 ._+()/-]+$")
        && bios?.Trim() is { } version && Regex.IsMatch(version, @"^\d{3,5}$") ? (name, version) : null;

    /// <summary>ASUS's name for a mouse GearTray knows, or null when ASUS lists no firmware for it.</summary>
    public static string? Listed(string? mouse) => mouse is null ? null : Mice.GetValueOrDefault(mouse);

    public static async Task<Package?> NewestBiosAsync(string board) => Parse(await AskAsync(board), null);
    public static async Task<Package?> NewestForMouseAsync(string listed) => Parse(await AskAsync(listed), listed);

    private static Task<string> AskAsync(string product) => Http.GetStringAsync(string.Format(CultureInfo.InvariantCulture, Url, Uri.EscapeDataString(product.Replace(' ', '-'))));

    /// <summary>ASUS's page for a board or mouse, for a person to look at.</summary>
    public static string Page(string product) => $"https://www.asus.com/supportonly/{Uri.EscapeDataString(product.ToLowerInvariant())}/helpdesk_bios/";

    /// <summary>
    /// The newest finished release in ASUS's answer (betas have IsRelease "0"), or null when it has none for this product.
    /// Throws when the answer isn't such a list.
    /// </summary>
    /// <param name="mouse">Null for a BIOS. Else the mouse: its firmware is titled with its name, beside other products' tools.</param>
    internal static Package? Parse(string json, string? mouse)
    {
        try
        {
            using var doc = JsonDocument.Parse(json.TrimStart('\uFEFF'));
            var result = doc.RootElement.GetProperty("Result");
            if (result.ValueKind == JsonValueKind.Null && Text(doc.RootElement, "Status") == "FAIL") return null; // a product ASUS doesn't have
            var all = new List<Package>();
            foreach (var group in result.GetProperty("Obj").EnumerateArray())
            {
                if (Text(group, "Name") != (mouse is null ? "BIOS" : "Firmware")) continue;
                foreach (var file in group.GetProperty("Files").EnumerateArray())
                {
                    string version = Text(file, "Version");
                    if (Text(file, "IsRelease") != "1" || !Regex.IsMatch(version, mouse is null ? @"^\d{3,5}$" : @"^\d{1,4}(\.\d{1,4}){3}$")) continue;
                    if (mouse is not null && !Text(file, "Title").StartsWith(mouse + " ", StringComparison.OrdinalIgnoreCase)) continue;
                    all.Add(new(version, DateTime.TryParseExact(Text(file, "ReleaseDate"), "yyyy/MM/dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null));
                }
            }
            return all.Aggregate((Package?)null, (best, p) => best is null || IsNewer(p.Version, best.Version) ? p : best);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        throw new InvalidDataException("ASUS's answer isn't its list of downloads");

        static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    }

    /// <summary>"4010" against "4004", "1.0.0.12" against "1.0.0.11". False when either isn't a version.</summary>
    internal static bool IsNewer(string a, string b)
    {
        static Version? Read(string v) => Version.TryParse(v.Contains('.') ? v : v + ".0", out var x) ? x : null;
        return Read(a) is { } x && Read(b) is { } y && x > y;
    }

    /// <summary>Takes an answer into the notes.</summary>
    /// <param name="installed">The version that's on it, or null when it doesn't say: then only a newer one than last time is news.</param>
    /// <returns>True when there's something to tell, once for each version.</returns>
    internal static bool Take(FirmwareNote note, string of, Package? found, string? installed, DateTime now)
    {
        bool same = note.Of == of;
        if (!same) (note.Of, note.Newest, note.Released, note.Noticed) = (of, "", null, null);
        if (found is null) return false; // not listed (now): what was known stays
        bool news = installed is not null ? IsNewer(found.Version, installed) && (note.Noticed is null || note.Newest != found.Version)
            : note.Newest.Length > 0 && IsNewer(found.Version, note.Newest);
        (note.Newest, note.Released) = (found.Version, found.Released);
        if (news) note.Noticed = now;
        else if (installed is not null && !IsNewer(found.Version, installed)) note.Noticed = null; // updated meanwhile
        return news;
    }

    /// <summary>An Xbox One S controller (045E:02EA) with firmware from before 2021, or null. Only by cable or Xbox Wireless Adapter does one say.</summary>
    internal static string? OldController(IEnumerable<GipDevice> devices) =>
        devices.FirstOrDefault(d => d is { VendorId: 0x045E, ProductId: 0x02EA, Firmware: { } f } && IsNewer("5.0.0.0", f))?.Firmware;

    /// <summary>Twice a year, a reminder to look oneself. The first time only starts the count.</summary>
    internal static bool TimeToLook(FirmwareSettings s, DateTime now)
    {
        bool time = s.Reminded is { } at && at <= now && now - at >= TimeSpan.FromDays(ReminderDays);
        if (time || s.Reminded is null || s.Reminded > now) s.Reminded = now;
        return time;
    }

    // ---------- in words ----------

    private static string Day(DateTime? d) => d is { } at ? $" of {at.ToString("d MMMM yyyy", CultureInfo.CurrentCulture)}" : "";

    public static string BiosText((string Board, string Bios)? board, FirmwareNote note) => board is not var (name, bios)
        ? "GearTray can only check ASUS motherboards. Look on the maker's page yourself."
        : note.Of != name ? $"BIOS {bios}. The newest: not checked yet."
        : note.Newest.Length == 0 ? $"BIOS {bios}. ASUS's list doesn't have this motherboard: look on its page yourself."
        : IsNewer(note.Newest, bios) ? $"BIOS {bios}. ASUS has a newer one: {note.Newest}{Day(note.Released)}."
        : note.Newest == bios ? $"BIOS {bios}, the newest{Day(note.Released)}."
        : $"BIOS {bios}, newer than ASUS's newest finished one ({note.Newest}{Day(note.Released)}).";

    public static string MouseText(string? mouse, FirmwareNote note) => mouse is null && note.Of.Length == 0 ? "No mouse seen yet."
        : (mouse ?? note.Of) is var name && Listed(name) is null ? $"GearTray can't check the {name}. Look in Armoury Crate yourself."
        : note.Of != name || note.Newest.Length == 0 ? "The newest: not checked yet."
        : note.Noticed is not null ? $"ASUS has brought out new firmware for the {name}: {note.Newest}{Day(note.Released)}."
        : $"Nothing new for the {name}. ASUS's newest is {note.Newest}{Day(note.Released)}; the mouse doesn't say whether it has that one.";

    public static string ControllerText(FirmwareNote note) => note.Newest.Length == 0 ? "Nothing known to be old, but GearTray can't check for the newest. The Xbox Accessories app can."
        : $"Firmware {note.Newest} is from before 2021. Microsoft has had newer firmware for this controller since then. If it works well, you can leave it.";

    public static string KeyboardText(string? version) => (version is null ? "" : $"Firmware {version}. ") + "GearTray can't check this one. Look on Razer's page yourself.";
    public const string HeadsetText = "GearTray can't check this one. Look in SteelSeries GG yourself; the Headset tab shows what's on it now.";
    public const string TabletText = "GearTray can't check this one. Only Wacom Center can, which comes with Wacom's own driver.";

    /// <summary>For the top of Insights, for a month after each was noticed.</summary>
    public static List<Finding> News(FirmwareSettings s, string? bios, DateTime now)
    {
        bool Recent(FirmwareNote n) => n.Noticed is { } at && now - at < TimeSpan.FromDays(NewsDays);
        var list = new List<Finding>();
        if (Recent(s.Motherboard) && bios is not null && IsNewer(s.Motherboard.Newest, bios)) list.Add(new($"ASUS has a newer BIOS for your motherboard: {s.Motherboard.Newest} (you have {bios}).", "Firmware…", Target));
        if (Recent(s.Mouse)) list.Add(new($"ASUS has new firmware for the {s.Mouse.Of}: {s.Mouse.Newest}.", "Firmware…", Target));
        if (Recent(s.Controller) && s.Controller.Newest.Length > 0) list.Add(new($"Your Xbox controller has old firmware ({s.Controller.Newest}).", "Firmware…", Target));
        return list;
    }

    public const string Target = "general.firmware";
}
