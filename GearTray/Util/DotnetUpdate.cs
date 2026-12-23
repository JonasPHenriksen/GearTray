using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GearTray.Util;

/// <summary>
/// Whether Microsoft has a newer .NET than the one inside GearTray.exe. The exe carries .NET with it, so Windows Update
/// doesn't patch it: only building GearTray again does (update.bat). Asked of Microsoft's public release list, a fixed
/// address that gets nothing about the user or the PC; only version numbers and dates are taken from the answer, and
/// nothing is downloaded or started here.
/// </summary>
internal static class DotnetUpdate
{
    private const string Url = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json";

    /// <param name="Security">The newest release fixes security holes.</param>
    public sealed record Answer(string Newest, bool Security, DateTime? Released, DateTime? SupportEnds);

    /// <summary>The .NET inside this exe.</summary>
    public static Version Inside => Environment.Version;

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        // The list is 7 KB: a misbehaving server can't make GearTray wait or hold memory.
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1 << 20 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GearTray");
        return http;
    }

    public static async Task<Answer> AskAsync() => Parse(await Http.GetStringAsync(Url), Inside);

    /// <summary>The entry for this .NET's own line (10.0). Throws when the answer isn't the list it should be.</summary>
    internal static Answer Parse(string json, Version inside)
    {
        string line = $"{inside.Major}.{inside.Minor}";
        try
        {
            using var doc = JsonDocument.Parse(json.TrimStart('\uFEFF'));
            foreach (var entry in doc.RootElement.GetProperty("releases-index").EnumerateArray())
            {
                if (Text(entry, "channel-version") != line) continue;
                string newest = Text(entry, "latest-runtime");
                if (!Regex.IsMatch(newest, @"^\d{1,4}\.\d{1,4}\.\d{1,6}$") || !newest.StartsWith(line + ".", StringComparison.Ordinal)) break;
                return new Answer(newest, entry.TryGetProperty("security", out var s) && s.ValueKind == JsonValueKind.True, Date(entry, "latest-release-date"), Date(entry, "eol-date"));
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        throw new InvalidDataException($"Microsoft's list doesn't say which .NET {line} is the newest");

        static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        static DateTime? Date(JsonElement e, string name) =>
            DateTime.TryParseExact(Text(e, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    public static bool IsNewer(string newest, Version inside) =>
        Version.TryParse(newest, out var v) && new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) > new Version(inside.Major, inside.Minor, Math.Max(inside.Build, 0));

    /// <summary>Asked less than so many days ago (a clock that was ahead then counts as long ago).</summary>
    public static bool AskedLately(DateTime? last, DateTime now, int days = 1) => last is { } at && at <= now && now - at < TimeSpan.FromDays(days);
}
