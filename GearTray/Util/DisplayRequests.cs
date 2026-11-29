using System.Diagnostics;

namespace GearTray.Util;

/// <summary>
/// Whether some program has asked Windows to keep the display on: what browsers (Netflix, YouTube) and video players do
/// while a video plays, and what keeps the monitor from going off then. Paused or hidden video drops the request; music
/// players don't make one. Read from <c>powercfg /requests</c> (needs admin, which GearTray has), at most once a minute
/// and only while asked (the screen is past its idle time), on a worker thread.
/// </summary>
public static class DisplayRequests
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(60);
    private static readonly object Gate = new();
    private static DateTime _readAt = DateTime.MinValue;
    private static bool _reading, _failed;
    private static string[] _holders = [];

    /// <summary>The programs holding a display request, as of the last read (empty: none). Starts a new read when old.</summary>
    public static string[] Holders()
    {
        lock (Gate)
        {
            if (!_failed && !_reading && DateTime.UtcNow - _readAt > MaxAge)
            {
                _reading = true;
                // An answer from an earlier idle stretch says nothing about now: count as on until the new one,
                // so the screen doesn't blink off for the moment the read takes.
                if (DateTime.UtcNow - _readAt > 2 * MaxAge) _holders = ["(checking)"];
                Task.Run(Refresh);
            }
            return _holders;
        }
    }

    private static void Refresh()
    {
        string[]? holders = null;
        try { holders = Read(); }
        catch (Exception ex) { Log.Warn("Display requests: " + ex.Message); }
        lock (Gate)
        {
            _reading = false;
            _readAt = DateTime.UtcNow;
            if (holders is null) { _failed = true; _holders = []; } // e.g. not elevated: behave as before
            else _holders = holders;
        }
    }

    /// <summary>Runs powercfg once and returns the DISPLAY holders, or null when it can't be read.</summary>
    public static string[]? Read()
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), "/requests")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi);
        if (p is null) return null;
        string output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return null; }
        if (p.ExitCode != 0)
        {
            Log.Warn($"Display requests: powercfg exited with {p.ExitCode}");
            return null;
        }
        return Parse(output);
    }

    /// <summary>
    /// The DISPLAY section lists one "[PROCESS] \Device\...\chrome.exe" (or [SERVICE]/[DRIVER]) line per request,
    /// followed by the reason, or "None.".
    /// </summary>
    public static string[] Parse(string output)
    {
        var holders = new List<string>();
        bool inDisplay = false, sawSection = false;
        foreach (var raw in output.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length > 1 && line[^1] == ':' && line[..^1].All(c => c is >= 'A' and <= 'Z'))
            {
                inDisplay = line == "DISPLAY:";
                sawSection |= inDisplay;
                continue;
            }
            if (inDisplay && line.StartsWith('['))
            {
                int close = line.IndexOf(']');
                string what = close >= 0 ? line[(close + 1)..].Trim() : line;
                int slash = what.LastIndexOf('\\');
                holders.Add(slash >= 0 && slash < what.Length - 1 ? what[(slash + 1)..] : what);
            }
        }
        if (!sawSection) throw new FormatException("no DISPLAY section in powercfg's output");
        return holders.ToArray();
    }
}
