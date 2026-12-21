using GearTray.UI;
using GearTray.Util;

namespace GearTray;

internal static class Program
{
    private static Mutex? _instance;

    /// <summary>Started by Windows after this GearTray crashed (see RegisterApplicationRestart below).</summary>
    public static bool RestartedAfterCrash { get; private set; }
    private const string RestartedArg = "--restarted";
    /// <summary>Started by a GearTray that exits to use imported settings; the argument after it is that one's process id.</summary>
    private const string RestartAfterArg = "--restart-after";

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string? commandLine, int flags);
    private const int RESTART_NO_PATCH = 4, RESTART_NO_REBOOT = 8;

    [STAThread]
    private static int Main(string[] args)
    {
        // --out FILE: send CLI output to a file (elevated runs can't redirect stdout).
        int oi = Array.FindIndex(args, a => a.Equals("--out", StringComparison.OrdinalIgnoreCase));
        StreamWriter? outFile = null;
        if (oi >= 0 && oi + 1 < args.Length)
        {
            outFile = new StreamWriter(args[oi + 1], append: false) { AutoFlush = true };
            Console.SetOut(outFile);
            args = args.Where((_, i) => i != oi && i != oi + 1).ToArray();
        }

        try
        {
            if (args.Length > 0 && args[0].Equals(Uninstaller.Command, StringComparison.OrdinalIgnoreCase))
                return Uninstaller.Run(args);

            // --trace is a global flag: the command is the first argument that isn't it.
            string first = args.FirstOrDefault(a => !a.Equals("--trace", StringComparison.OrdinalIgnoreCase))?.ToLowerInvariant() ?? "";
            if (Cli.Commands.Contains(first))
                return Cli.Run(args);

            if (args.Length > 1 && args[0].Equals("--screenshot", StringComparison.OrdinalIgnoreCase))
            {
                // --history DIR: show the Insights tab with the history in DIR (e.g. made by --history-sample).
                if (args.Length > 3 && args[2].Equals("--history", StringComparison.OrdinalIgnoreCase)) TrayContext.HistoryDirectoryOverride = args[3];
                return Screenshot(args[1]);
            }

            // The GearTray that started this one is exiting: it has to let go of the devices and the single-instance lock
            // first (else this start would only open its window and end).
            if (first == RestartAfterArg)
            {
                if (args.Length > 1 && int.TryParse(args[1], out int pid)) WaitForExit(pid);
                return RunTray(fromStartupTask: false);
            }

            // A mistyped command must not end up in tray mode (that opens the running GearTray's window and returns 0).
            if (first.StartsWith("--") && first != "--startup" && first != RestartedArg)
                return Cli.Usage(first);

            RestartedAfterCrash = args.Contains(RestartedArg, StringComparer.OrdinalIgnoreCase);
            return RunTray(fromStartupTask: args.Contains("--startup", StringComparer.OrdinalIgnoreCase));
        }
        finally
        {
            outFile?.Dispose();
        }
    }

    private static int RunTray(bool fromStartupTask)
    {
        // A launch that only hands over (to the running GearTray or to the startup task) logs nothing: without admin
        // rights its log would be %APPDATA%\GearTray, a folder the installed GearTray doesn't otherwise use.
        if (!AcquireInstanceLock())
        {
            DeviceChangeWindow.SignalRunningInstance(); // already running: just open its settings window
            return 0;
        }

        // Started by hand (or by Windows after a crash) without admin rights: prefer the elevated instance via the
        // startup task (no UAC prompt).
        if (!fromStartupTask && !Elevation.IsAdmin && Elevation.StartupTaskExists())
        {
            ReleaseInstanceLock();
            if (Elevation.RunStartupTask()) return 0;
            if (!AcquireInstanceLock()) return 0;
        }

        Log.Info($"startup: tray mode, from task {fromStartupTask}, admin {Elevation.IsAdmin}, session {System.Diagnostics.Process.GetCurrentProcess().SessionId}, exe {Environment.ProcessPath}"
                 + (RestartedAfterCrash ? ", restarted by Windows after a crash" : ""));
        // This process runs the tray now. A GearTray that crashed or was ended in Task Manager can leave its FPS trace
        // session running in Windows; stop it (one quick call; stopping a trace needs admin rights).
        if (Elevation.IsAdmin)
        {
            try { FpsCounter.StopLeftoverSession(); }
            catch (Exception ex) { Log.Warn("Leftover FPS trace: " + ex.Message); }
        }
        // If this GearTray crashes or hangs after running for at least a minute, Windows starts it again (with
        // --restarted; without admin rights that start hands over to the logon task as above). Not after Windows
        // restarts for updates, and not for a normal exit, an update's exit, or being ended in Task Manager.
        int rr = RegisterApplicationRestart(RestartedArg, RESTART_NO_PATCH | RESTART_NO_REBOOT);
        if (rr != 0) Log.Warn($"Restart after a crash couldn't be set up (0x{rr:X8})");
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("Unhandled UI error", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Fatal error", e.ExceptionObject as Exception);

        ApplicationConfiguration.Initialize();
        Log.Info("startup: UI initialized");
        Application.Run(new TrayContext());
        ReleaseInstanceLock();
        return 0;
    }

    /// <summary>Diagnostics: open the settings window off-screen, render each tab to DIR\tab-*.png, exit.</summary>
    private static int Screenshot(string dir)
    {
        ApplicationConfiguration.Initialize();
        // Only the window is wanted: no keyboard hook, devices, history or screen next to the installed GearTray.
        TrayContext.PreviewOnly = true;
        var tray = new TrayContext();
        var form = new SettingsForm(tray) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
        form.Shown += async (_, _) =>
        {
            try { await form.CaptureTabsAsync(dir); }
            catch (Exception ex) { Log.Error("Screenshot", ex); }
            tray.ExitThread();
        };
        form.Show();
        Application.Run(tray);
        return 0;
    }

    /// <summary>
    /// Starts this exe again, as this GearTray exits (imported settings): the new one waits until this process has
    /// ended. Started directly, so it has the same rights as this one (with admin rights, no UAC prompt).
    /// </summary>
    public static void StartAgainAfterExit()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!,
                $"{RestartAfterArg} {Environment.ProcessId}") { UseShellExecute = false });
        }
        catch (Exception ex) { Log.Error("GearTray couldn't start itself again", ex); }
    }

    private static void WaitForExit(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            if (!p.WaitForExit(30_000)) Log.Warn($"The GearTray before this one (process {pid}) hasn't exited after 30 s");
        }
        catch (ArgumentException) { } // already gone
        catch (InvalidOperationException) { }
    }

    public static bool AcquireInstanceLock()
    {
        try
        {
            var m = new Mutex(initiallyOwned: true, @"Local\GearTray.Instance", out bool created);
            if (!created) { m.Dispose(); return false; }
            _instance = m;
            return true;
        }
        catch (UnauthorizedAccessException) { return false; } // an elevated instance owns it
    }

    public static void ReleaseInstanceLock()
    {
        if (_instance is null) return;
        try { _instance.ReleaseMutex(); } catch (ApplicationException) { }
        _instance.Dispose();
        _instance = null;
    }
}
