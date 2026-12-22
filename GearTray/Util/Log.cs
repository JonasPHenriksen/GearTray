namespace GearTray.Util;

public static class Log
{
    private static readonly object Gate = new();

    /// <summary>%APPDATA%\GearTray: settings and log of a GearTray running without admin rights.</summary>
    public static string UserDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GearTray");

    /// <summary>
    /// Where settings and the log are kept. With admin rights (the installed GearTray, started by its logon task)
    /// that's C:\Program Files\GearTray\Data, which only administrators can change. %APPDATA%\GearTray can be changed
    /// by every program the user runs: one could swap the folder for a link and turn the log's writes and renames
    /// into writes and moves of other files with admin rights, or edit settings an elevated GearTray acts on (the
    /// macros it types). Without admin rights writing there is no such risk, so it stays %APPDATA%\GearTray.
    /// </summary>
    public static string Directory { get; } = Elevation.IsAdmin ? Elevation.DataDir : UserDirectory;
    public static string FilePath { get; } = Path.Combine(Directory, "log.txt");

    /// <summary>
    /// Nothing goes to the log file: for the offline checks, which break things on purpose and mustn't leave alarming lines
    /// in the installed GearTray's log (or make %APPDATA%\GearTray for them).
    /// </summary>
    public static bool NoFile { get; set; }

    /// <summary>Also echo log lines to stdout (CLI mode).</summary>
    public static bool Echo { get; set; }

    /// <summary>
    /// Marks every line, right after the level ("cli" for command-line runs): elevated test runs write to the same
    /// log.txt as the installed GearTray, and their lines must not pass for the app's own.
    /// </summary>
    public static string? Tag { get; set; }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);

    /// <summary>
    /// The first line as always (msg: Type: Message), then the whole exception (inner ones and stack traces) indented
    /// by four spaces, so where it happened can be found afterwards. One write, so other threads' lines can't land in it.
    /// </summary>
    public static void Error(string msg, Exception? ex = null)
    {
        if (ex is null) { Write("ERROR", msg); return; }
        string first = $"{msg}: {ex.GetType().Name}: {ex.Message}";
        if (ex.StackTrace is null && ex.InnerException is null) { Write("ERROR", first); return; } // never thrown: nothing more to say
        var details = ex.ToString().Split('\n').Select(l => "    " + l.TrimEnd('\r'));
        Write("ERROR", first + Environment.NewLine + string.Join(Environment.NewLine, details));
    }

    public static string Hex(ReadOnlySpan<byte> data, int max = 32) =>
        Convert.ToHexString(data[..Math.Min(max, data.Length)]) + (data.Length > max ? "…" : "");

    private static void Write(string level, string msg)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {(Tag is null ? "" : $"({Tag}) ")}{msg}";
        lock (Gate)
        {
            if (!NoFile) try
            {
                System.IO.Directory.CreateDirectory(Directory);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 1_000_000) File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
            catch (Exception ex) { if (Echo) Console.WriteLine($"(log file write failed: {ex.GetType().Name}: {ex.Message})"); }
            if (Echo) Console.WriteLine(line);
        }
    }
}
