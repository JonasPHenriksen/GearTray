using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace GearTray.Util;

/// <summary>
/// Asks a game's store whether it lists HDR: Steam by the game's number, the Microsoft Store by its id, and for a game from
/// anywhere else Steam again, by its name (only a game with exactly that name counts). Nothing but yes or no is taken from an
/// answer. A yes can be relied on; a no can't: Red Dead Redemption 2 has HDR and Steam doesn't list it. Neither
/// address is documented for programs, though Steam's has been the same for years: if one changes, the PC tab says that the look-up
/// didn't work, and the user's own ticks count as before.
/// </summary>
internal static class HdrLookup
{
    /// <summary>"HDR available" among the features Steam lists for a game.</summary>
    private const int SteamHdr = 61;
    private const string App = "https://store.steampowered.com/api/appdetails?appids={0}&filters=categories",
        Search = "https://store.steampowered.com/api/storesearch/?term={0}&cc=us&l=english",
        Product = "https://displaycatalog.mp.microsoft.com/v7.0/products?bigIds={0}&market=US&languages=en-us";

    // As for the firmware: no redirects, no cookies, and GearTray doesn't name itself. The longest answer is some 100 KB.
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 4 << 20 };

    /// <summary>Whether its store lists HDR; null when no store knows the game. Throws when there's no proper answer.</summary>
    public static async Task<bool?> AskAsync(HdrGame game)
    {
        if (game.Steam is int id) return FromSteam(await Get(App, id.ToString(CultureInfo.InvariantCulture)), id);
        if (game.Store is { } store && FromMicrosoft(await Get(Product, store), store) is { } listed) return listed;
        if (Plain(game.Name).Length < 2) return null;
        return Find(await Get(Search, game.Name), game.Name) is int found ? FromSteam(await Get(App, found.ToString(CultureInfo.InvariantCulture)), found) : null;
    }

    private static Task<string> Get(string address, string what) => Http.GetStringAsync(string.Format(CultureInfo.InvariantCulture, address, Uri.EscapeDataString(what)));

    internal static bool? FromSteam(string json, int id) => Read<bool?>("Steam", json, root =>
    {
        var app = root.GetProperty(id.ToString(CultureInfo.InvariantCulture));
        if (!app.GetProperty("success").GetBoolean()) return null; // not in the store (any more)
        var data = app.GetProperty("data");
        // A game without any features has [] here.
        return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("categories", out var all) && all.EnumerateArray().Any(c => c.GetProperty("id").GetInt32() == SteamHdr);
    });

    /// <summary>The number of the game with exactly this name, or null: a search also finds add-ons, and quite other games.</summary>
    internal static int? Find(string json, string name) => Read<int?>("Steam", json, root =>
    {
        foreach (var item in root.GetProperty("items").EnumerateArray())
            if (item.GetProperty("type").GetString() == "app" && Plain(item.GetProperty("name").GetString() ?? "") == Plain(name)) return item.GetProperty("id").GetInt32();
        return null;
    });

    internal static bool? FromMicrosoft(string json, string id) => Read<bool?>("The Microsoft Store", json, root =>
    {
        foreach (var product in root.GetProperty("Products").EnumerateArray())
        {
            if (!string.Equals(product.GetProperty("ProductId").GetString(), id, StringComparison.OrdinalIgnoreCase)) continue;
            if (!product.GetProperty("Properties").TryGetProperty("Attributes", out var all) || all.ValueKind != JsonValueKind.Array) return false;
            // Listed for the Xbox and for the PC separately.
            return all.EnumerateArray().Any(a => a.GetProperty("Name").GetString() == "CapabilityHDR" && a.TryGetProperty("ApplicablePlatforms", out var on)
                                                 && on.ValueKind == JsonValueKind.Array && on.EnumerateArray().Any(p => p.GetString() == "Desktop"));
        }
        return null;
    });

    private static T Read<T>(string who, string json, Func<JsonElement, T> take)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return take(doc.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException($"{who}'s answer isn't what it used to be");
        }
    }

    /// <summary>A name without what shops write differently: ™, case, spaces, punctuation.</summary>
    internal static string Plain(string name) => new([.. name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
}
