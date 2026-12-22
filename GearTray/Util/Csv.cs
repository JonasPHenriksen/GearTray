using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace GearTray.Util;

/// <summary>Writing and reading the history's CSV files (comma-separated, invariant numbers, local times).</summary>
public static class Csv
{
    public const string TimeFormat = "yyyy-MM-dd HH:mm:ss";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>One line: numbers with up to two decimals, times as TimeFormat, null as empty, text quoted when needed.</summary>
    public static string Line(params object?[] values)
    {
        var sb = new StringBuilder(160);
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0) sb.Append(',');
            switch (values[i])
            {
                case null: break;
                case double d: if (double.IsFinite(d)) sb.Append(d.ToString("0.##", CultureInfo.InvariantCulture)); break;
                case float f: if (float.IsFinite(f)) sb.Append(f.ToString("0.##", CultureInfo.InvariantCulture)); break;
                case DateTime t: sb.Append(t.ToString(TimeFormat, CultureInfo.InvariantCulture)); break;
                case bool b: sb.Append(b ? '1' : '0'); break;
                case IFormattable n: sb.Append(n.ToString(null, CultureInfo.InvariantCulture)); break;
                default: Text(sb, values[i]!.ToString() ?? ""); break;
            }
        }
        return sb.ToString();
    }

    private static void Text(StringBuilder sb, string s)
    {
        s = s.Replace('\r', ' ').Replace('\n', ' ');
        if (s.AsSpan().IndexOfAny(",\"") < 0) { sb.Append(s); return; }
        sb.Append('"').Append(s.Replace("\"", "\"\"")).Append('"');
    }

    /// <summary>Splits one line, honouring quotes.</summary>
    public static string[] Split(string line)
    {
        if (!line.Contains('"')) return line.Split(',');
        var parts = new List<string>();
        var cur = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cur.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { parts.Add(cur.ToString()); cur.Clear(); }
            else cur.Append(c);
        }
        parts.Add(cur.ToString());
        return [.. parts];
    }

    /// <summary>The lines of a .csv or .csv.gz file, header included; nothing if it can't be read.</summary>
    public static IEnumerable<string> ReadLines(string path)
    {
        Stream s;
        try { s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (Exception) { yield break; }
        using (s)
        {
            Stream text = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? new GZipStream(s, CompressionMode.Decompress) : s;
            using var reader = new StreamReader(text, Utf8);
            string? line;
            while (true)
            {
                try { line = reader.ReadLine(); }
                catch (Exception) { yield break; } // a .gz cut short
                if (line is null) yield break;
                yield return line;
            }
        }
    }

    /// <summary>Rows as column → value maps (by the file's header), skipping the header and blank lines.</summary>
    public static IEnumerable<Dictionary<string, string>> Rows(string path)
    {
        string[]? header = null;
        foreach (var line in ReadLines(path))
        {
            if (line.Length == 0) continue;
            var cells = Split(line);
            if (header is null) { header = cells; continue; }
            if (cells.Length > 0 && cells[0] == header[0]) continue; // a header again (file appended after being recreated)
            var row = new Dictionary<string, string>(header.Length, StringComparer.Ordinal);
            for (int i = 0; i < header.Length && i < cells.Length; i++) row[header[i]] = cells[i];
            yield return row;
        }
    }

    public static double? Num(this Dictionary<string, string> row, string column) =>
        row.TryGetValue(column, out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;

    public static string Str(this Dictionary<string, string> row, string column) => row.TryGetValue(column, out var s) ? s : "";

    public static DateTime? Time(this Dictionary<string, string> row, string column) =>
        row.TryGetValue(column, out var s) && DateTime.TryParseExact(s, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t
        : row.TryGetValue(column, out s) && DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out t) ? t : null;

    /// <summary>Files already checked for a cut-off last line in this run.</summary>
    private static readonly HashSet<string> Checked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Adds text at the end of a file, after the header if the file is new or empty (a file without one can't be read).
    /// The first time in a run, a file that ends mid-line (a power cut while it was written) gets a line break first, so
    /// the half line doesn't swallow the next row.
    /// </summary>
    public static void Append(string path, string header, string text)
    {
        bool check;
        lock (Checked) check = !Checked.Contains(path);
        using var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        bool cut = false;
        if (fs.Length == 0) text = header + "\n" + text;
        else if (check)
        {
            fs.Seek(-1, SeekOrigin.End);
            cut = fs.ReadByte() != '\n';
        }
        fs.Seek(0, SeekOrigin.End);
        var bytes = Utf8.GetBytes(cut ? "\n" + text : text);
        fs.Write(bytes);
        if (check) lock (Checked) Checked.Add(path);
    }
}
