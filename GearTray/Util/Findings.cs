using System.Text.RegularExpressions;

namespace GearTray.Util;

/// <summary>Something worth a look at the top of Insights, and where it's dealt with.</summary>
/// <param name="Target">A tab or block of the window ("pc.screens"), a page of Windows' Settings ("ms-settings:…"), or null.</param>
internal sealed record Finding(string Text, string? Button, string? Target);

/// <summary>A program that starts with Windows, for Findings.</summary>
internal sealed record StartingProgram(string EventName, string Title, bool On);

/// <summary>What the history and the PC as it is now have to say together: what stands out, and what a change did to the games.</summary>
internal static class Findings
{
    /// <summary>Only what's really there and worth doing something about; an empty list is the normal case.</summary>
    public static List<Finding> Look(DateTime now, IReadOnlyList<Displays.ScreenInfo> screens, IReadOnlyList<StartingProgram> startup, IReadOnlyList<DiskWarning> disks,
        IReadOnlyList<History.EventRow> events, bool recording)
    {
        var list = new List<Finding>();
        var week = events.Where(e => e.Time >= now.AddDays(-7)).ToList();

        foreach (var d in disks)
            list.Add(d.Key.StartsWith("space ", StringComparison.Ordinal) ? new($"{d.Text}.", "Windows' storage page…", "ms-settings:storagesense") : new($"{d.Title}: {d.Text}.", null, null));

        foreach (var s in screens)
            if (s.Rates.Count > 0 && s.Rates.Max() is var best && best >= s.Hz * 1.2)
                list.Add(new($"The {s.Name} runs at {s.Hz} Hz, and could do {best} Hz at this resolution.", "Refresh rate…", "pc.screens"));

        foreach (var e in week.Where(e => e.Kind == "startup").OrderByDescending(e => e.Time))
            if (startup.FirstOrDefault(p => p.On && e.Text.StartsWith($"Starts by itself now: the {p.EventName}: ", StringComparison.Ordinal)) is { } program)
            {
                string text = $"{program.Title} starts with Windows since {e.Time:d MMMM}.";
                if (list.All(f => f.Text != text)) list.Add(new(text, "Startup programs…", "pc.startup"));
            }

        foreach (string part in new[] { "CPU", "GPU" })
        {
            var hot = week.Where(e => e.Kind == "busy").Select(e => Regex.Match(e.Text, $@"^{part} at \d+ °C or more for .+? \(up to (\d+) °C\)")).Where(m => m.Success).ToList();
            if (hot.Count > 0)
                list.Add(new($"The {part} ran hot {(hot.Count == 1 ? "once" : $"{hot.Count} times")} in the last 7 days (up to {hot.Max(m => int.Parse(m.Groups[1].Value))} °C).", "Temperatures now…", "pc.hardware"));
        }

        int stutters = week.Count(e => e.Kind == "busy" && e.Text.Contains(" stuttered: ", StringComparison.Ordinal));
        if (recording && stutters >= 3)
            list.Add(new($"Games stuttered {stutters} times in the last 7 days, and Windows' background recording is on: it takes some of the graphics card all the time.", "Games…", "pc.games"));
        return list;
    }

    // ---------- before and after ----------

    /// <summary>A game's sessions on one side of a change: averages weighted by their length.</summary>
    public sealed record Side(int Sessions, double Fps, double? Low, double? GpuTemp, double? GpuPower);
    public sealed record Comparison(DateTime Time, string Change, string Game, Side Before, Side After);

    public const int MinSessions = 2, MinMinutes = 10;
    private static readonly TimeSpan Together = TimeSpan.FromHours(1), Reach = TimeSpan.FromDays(60);

    /// <summary>Settings that make no difference to a game's frame rate.</summary>
    private static readonly string[] Beside = ["Mouse acceleration: ", "Pointer speed: ", "Screens turn off: ", "The PC sleeps: "];

    private static bool Counts(History.EventRow e) =>
        (e.Kind == "setting" && !Beside.Any(b => e.Text.StartsWith(b, StringComparison.Ordinal))) || (e.Kind == "change" && e.Text.StartsWith("GPU driver: ", StringComparison.Ordinal));

    /// <summary>
    /// For each change of a setting (or of the graphics driver) and each game: its sessions since the change before that
    /// one, against those until the next. Changes within an hour count as one if no session lies between them, and one that
    /// was undone again doesn't count at all. A new driver is only noticed at the daily check, so the day before that is
    /// neither before nor after. Only with enough on both sides; newest change first.
    /// </summary>
    public static List<Comparison> Compare(IEnumerable<History.EventRow> events, IReadOnlyList<History.SessionRow> sessions)
    {
        var changes = new List<(DateTime From, DateTime To, List<string> What)>();
        foreach (var e in events.Where(Counts).OrderBy(e => e.Time))
            if (changes.Count > 0 && e.Kind == "setting" && e.Time - changes[^1].To <= Together && !sessions.Any(s => s.Start >= changes[^1].To && s.End <= e.Time))
            {
                changes[^1].What.Add(e.Text);
                changes[^1] = changes[^1] with { To = e.Time };
            }
            else changes.Add((e.Kind == "change" ? e.Time.AddDays(-1) : e.Time, e.Time, [e.Text]));
        changes = [.. changes.Select(c => c with { What = Net(c.What) }).Where(c => c.What.Count > 0)];

        var usable = sessions.Where(s => s.Minutes >= MinMinutes && s.FpsAvg is not null).ToList();
        var list = new List<Comparison>();
        for (int i = changes.Count - 1; i >= 0; i--)
        {
            var (from, to, what) = changes[i];
            var since = new[] { i > 0 ? changes[i - 1].To : DateTime.MinValue, from - Reach }.Max();
            var until = new[] { i + 1 < changes.Count ? changes[i + 1].From : DateTime.MaxValue, to + Reach }.Min();
            foreach (var game in usable.GroupBy(s => s.Game).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var before = game.Where(s => s.Start >= since && s.End <= from).ToList();
                var after = game.Where(s => s.Start >= to && s.End <= until).ToList();
                if (before.Count >= MinSessions && after.Count >= MinSessions) list.Add(new(from, string.Join("; ", what), game.Key, Sum(before), Sum(after)));
            }
        }
        return list;
    }

    /// <summary>What several changes come down to: "X: a → b" and "X: b → c" are "X: a → c", and nothing if c is a.</summary>
    private static List<string> Net(List<string> what)
    {
        var first = new Dictionary<string, (string Old, string New)>();
        var order = new List<string>();
        foreach (string text in what)
        {
            var m = Regex.Match(text, "^(?<name>.+?): (?<old>.*) → (?<new>.*)$");
            string name = m.Success ? m.Groups["name"].Value : text;
            if (!first.TryGetValue(name, out var was)) order.Add(name);
            first[name] = m.Success ? (was.Old ?? m.Groups["old"].Value, m.Groups["new"].Value) : (text, "");
        }
        return [.. order.Where(n => first[n].Old != first[n].New).Select(n => first[n] is (var text, "") && text == n ? n : $"{n}: {first[n].Old} → {first[n].New}")];
    }

    private static Side Sum(List<History.SessionRow> sessions)
    {
        double? Mean(Func<History.SessionRow, double?> value)
        {
            var with = sessions.Where(s => value(s) is not null).ToList();
            return with.Count == 0 ? null : with.Sum(s => value(s)!.Value * s.Minutes) / with.Sum(s => s.Minutes);
        }
        return new Side(sessions.Count, Mean(s => s.FpsAvg)!.Value, Mean(s => s.FpsLow), Mean(s => s.GpuTempMax), Mean(s => s.GpuPower));
    }
}
