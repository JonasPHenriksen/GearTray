using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace GearTray.Util;

public static class Elevation
{
    public const string TaskName = "GearTray";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GearTray";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileExW(string existing, string? newName, int flags);
    private const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(int eventId, uint flags, string? item1, IntPtr item2);
    private const int SHCNE_UPDATEITEM = 0x2000;
    private const uint SHCNF_PATHW = 0x0005;

    public static bool IsAdmin
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public static string ExePath => Environment.ProcessPath ?? Application.ExecutablePath;

    /// <summary>What's different when GearTray runs without admin rights (shown in the tray, General tab and status bar).</summary>
    public const string WithoutAdminNote =
        "Without admin rights there's no keyboard lighting, FPS, CPU temperature or disk health, and settings and " +
        "history are kept separately (in %APPDATA%\\GearTray) from the installed GearTray's.";

    /// <summary>Relaunch this exe elevated (UAC prompt) with the given arguments. Returns false if the user declined.</summary>
    public static bool RunElevated(string args, bool wait)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo(ExePath, args) { UseShellExecute = true, Verb = "runas" });
            if (wait) p?.WaitForExit();
            return p is not null && (!wait || p.ExitCode == 0);
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // UAC cancelled
    }

    public static bool StartupTaskExists() => RunSchtasks($"/Query /TN \"{TaskName}\"", out _) == 0;

    /// <summary>Start the elevated instance through the scheduled task (no UAC prompt).</summary>
    public static bool RunStartupTask() => RunSchtasks($"/Run /TN \"{TaskName}\"", out _) == 0;

    public static string InstallDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GearTray");
    public static string InstalledExe => Path.Combine(InstallDir, "GearTray.exe");
    /// <summary>Settings and log of a GearTray running with admin rights (see Log.Directory).</summary>
    public static string DataDir => Path.Combine(InstallDir, "Data");

    /// <summary>
    /// Copy this exe to Program Files (only admins can change files there, so nobody can swap the file the
    /// elevated task runs), add a Start menu shortcut and an entry in Settings > Apps > Installed apps, and register
    /// a logon task that starts it with admin rights. Must be called from an elevated process. Task XML is used
    /// so there is no 72-hour limit.
    /// </summary>
    /// <returns>True when this exe is another one than the installed GearTray, which then still has to be started.</returns>
    public static bool InstallStartupTask()
    {
        using var me = WindowsIdentity.GetCurrent();
        var user = me.User!;
        Directory.CreateDirectory(InstallDir);
        // Settings hold what macros type and the weather place, the history what this PC did: for this user, not for every
        // account and Store app on the PC, which may read the rest of Program Files.
        new DirectoryInfo(DataDir).Create();
        new DirectoryInfo(DataDir).SetAccessControl(DataRights(user));
        // First under another name, before the running GearTray is stopped and its task replaced: if Windows won't have the
        // new task, everything stays as it was.
        string xml = TaskXml(me.Name, user.Value, InstalledExe);
        RegisterTask(TaskName + " (trying out the new task)", xml, user, keep: false);
        bool copied = !IsInstalledExe(ExePath);
        if (copied)
        {
            if (!UI.DeviceChangeWindow.AskRunningInstanceToExit(10_000)) Log.Warn("The running GearTray didn't exit when asked");
            // The signed PawnIO module for CPU temperature travels next to the exe when it's there.
            string module = Path.Combine(Path.GetDirectoryName(ExePath)!, "AMDFamily17.bin");
            if (File.Exists(module)) File.Copy(module, Path.Combine(InstallDir, "AMDFamily17.bin"), overwrite: true);
            if (SourceOf(ExePath) is { } source) File.WriteAllText(SourceFile, source);
            try { File.Copy(ExePath, InstalledExe, overwrite: true); }
            catch (IOException ex) { throw new IOException("Couldn't update GearTray in Program Files. Exit the running GearTray first.", ex); }
        }
        CreateStartMenuShortcut(InstalledExe);
        RegisterUninstallEntry();
        // Explorer caches icons: tell it the exe and the shortcut changed, so a new icon shows at once.
        SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW, InstalledExe, IntPtr.Zero);
        SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW, StartMenuShortcut, IntPtr.Zero);

        // A new task rather than a change to one that's there: somebody else may have made that, and kept rights to it.
        if (StartupTaskExists()) UninstallStartupTask();
        RegisterTask(TaskName, xml, user, keep: true);
        return copied;
    }

    /// <summary>
    /// An update (build.bat -Update): installs this exe and starts it. If that fails halfway, or the new one doesn't come
    /// up or stay up, the one from before is put back and started.
    /// </summary>
    /// <returns>Null when the new GearTray runs, else what happened.</returns>
    public static string? InstallUpdate()
    {
        if (IsInstalledExe(ExePath)) return "This is the installed GearTray itself: there's nothing to update.";
        string previous = Path.Combine(InstallDir, "GearTray.previous.exe");
        bool had = File.Exists(InstalledExe);
        if (had) File.Copy(InstalledExe, previous, overwrite: true); // failing here ends the update with nothing changed
        string wrong;
        try
        {
            InstallStartupTask();
            if (StartInstalled() && StaysUp()) return null;
            wrong = "The new GearTray doesn't come up";
        }
        catch (Exception ex)
        {
            Log.Error("Update: installing", ex);
            wrong = $"The new GearTray couldn't be installed ({ex.Message})";
        }
        return had ? $"{wrong}. {PutBack(previous)}" : $"{wrong}. {NotStartedNote}";
    }

    /// <summary>The GearTray from before an update in its place again, with a logon task, and running. Each step on its own: the next can still help.</summary>
    private static string PutBack(string previous)
    {
        Log.Warn("Update: putting the GearTray from before back");
        string? problem = null;
        void Try(string what, Action step)
        {
            try { step(); }
            catch (Exception ex) { Log.Error($"Update: {what}", ex); problem ??= ex.Message; }
        }
        Try("ending the new one", StopInstalled);
        // Moved, which needs no room on the disk. Not at all when the new one never got there: it may still be in use.
        Try("the exe from before", () => { if (!SameContents(previous, InstalledExe)) File.Move(previous, InstalledExe, overwrite: true); });
        Try("the logon task", () =>
        {
            if (StartupTaskExists()) return;
            using var me = WindowsIdentity.GetCurrent();
            RegisterTask(TaskName, TaskXml(me.Name, me.User!.Value, InstalledExe), me.User, keep: true);
        });
        Try("the entry in Installed apps", RegisterUninstallEntry);
        if (StartInstalled() && problem is null) return "The one from before is back and running.";
        return (problem is null ? "The one from before is back, but it doesn't start. " : $"Putting the one from before back didn't work either ({problem}). ") + NotStartedNote;
    }

    private static bool SameContents(string a, string b)
    {
        if (!File.Exists(b) || new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using FileStream x = File.OpenRead(a), y = new(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return System.Security.Cryptography.SHA256.HashData(x).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(y));
    }

    /// <summary>
    /// The same GearTray is still there after a while, with admin rights, and answers: its window alone is there before
    /// the rest of its start has run.
    /// </summary>
    private static bool StaysUp()
    {
        int first = UI.DeviceChangeWindow.RunningPid();
        for (int s = 0; s < 15; s++)
        {
            Thread.Sleep(1000);
            if (first == 0 || UI.DeviceChangeWindow.RunningPid() != first) return false;
        }
        return UI.DeviceChangeWindow.RequestStatus(out int pid) == UI.DeviceChangeWindow.StatusInDataFolder && pid == first;
    }

    /// <summary>Asks the installed GearTray to exit, and ends it if it doesn't. Only in this session: another user's is theirs.</summary>
    private static void StopInstalled()
    {
        UI.DeviceChangeWindow.AskRunningInstanceToExit(10_000);
        using var me = Process.GetCurrentProcess();
        foreach (var p in Process.GetProcessesByName("GearTray"))
            using (p)
                try
                {
                    if (p.Id == me.Id || p.SessionId != me.SessionId || !IsInstalledExe(p.MainModule?.FileName ?? "?")) continue;
                    p.Kill();
                    p.WaitForExit(5000);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { } // gone already
    }
    private static string SourceFile => Path.Combine(DataDir, "source-folder.txt");

    /// <summary>The folder this exe was built in: the one above publish\, with update.bat and the source in it. Null: it wasn't.</summary>
    internal static string? SourceOf(string exe)
    {
        string? publish = Path.GetDirectoryName(Path.GetFullPath(exe)), folder = Path.GetDirectoryName(publish);
        return folder is not null && Path.GetFileName(publish)!.Equals("publish", StringComparison.OrdinalIgnoreCase)
               && File.Exists(Path.Combine(folder, "update.bat")) && File.Exists(Path.Combine(folder, "GearTray", "GearTray.csproj")) ? folder : null;
    }

    /// <summary>Where the installed GearTray was built, as its installer noted, or this exe if it isn't installed. Null: not known.</summary>
    public static string? SourceFolder()
    {
        if (SourceOf(ExePath) is { } here) return here;
        try { return File.ReadAllText(SourceFile).Trim() is { Length: > 0 } folder && Path.IsPathFullyQualified(folder) ? folder : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The Data folder's own rights, not Program Files': SYSTEM and administrators change it, this user reads it.</summary>
    internal static DirectorySecurity DataRights(SecurityIdentifier user)
    {
        var rights = new DirectorySecurity();
        rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        void Allow(SecurityIdentifier who, FileSystemRights what) => rights.AddAccessRule(new FileSystemAccessRule(who, what,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        Allow(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
        Allow(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl);
        Allow(user, FileSystemRights.ReadAndExecute);
        return rights;
    }

    /// <summary>
    /// The logon task: when this user signs in, Windows' SYSTEM account runs "GearTray.exe --start-for SID", which starts
    /// GearTray for them with admin rights and a clean environment (see CleanStart for why not simply as the user).
    ///
    /// No RunLevel in it, and there mustn't be one: whoever may run a task may also run it as themselves instead of as its
    /// account (TASK_RUN_AS_SELF). With "HighestAvailable" that would be GearTray.exe with the user's admin rights and the
    /// user's own environment variables, without a prompt, which is just what this is here to prevent. Without it, it's
    /// an ordinary start without admin rights, which does nothing. For SYSTEM Windows ignores the RunLevel.
    /// </summary>
    internal static string TaskXml(string user, string sid, string exe) => $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Starts GearTray, control for gaming peripherals, with admin rights (the Razer keyboard needs them). Runs for a moment as SYSTEM, so GearTray gets none of the user's environment variables, which any program can change.</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{Escape(user)}</UserId><Delay>PT5S</Delay></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>S-1-5-18</UserId></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{Escape(exe)}</Command><Arguments>{CleanStart.Command} {Escape(sid)}</Arguments></Exec></Actions>
            </Task>
            """;

    /// <summary>
    /// Who may do what with the task: SYSTEM and administrators everything, this user look at it and run it (0x1200a9:
    /// read and execute), so opening GearTray from the Start menu needs no UAC prompt. Nobody else sees it. A task that
    /// runs as SYSTEM is otherwise for administrators only.
    /// </summary>
    internal static string TaskRights(string sid) => $"D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;0x1200a9;;;{sid})";

    /// <summary>
    /// Through Windows' Task Scheduler objects rather than schtasks.exe, which can't set who may run the task. Nothing is
    /// written to a file on the way, so there's nothing another program could change.
    /// </summary>
    /// <param name="keep">False: only see whether Windows takes it, then take it away again.</param>
    private static void RegisterTask(string name, string xml, SecurityIdentifier user, bool keep)
    {
        const int CreateOrUpdate = 6, ServiceAccount = 5, DaclInformation = 4;
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("0F87369F-A4E5-4CFC-BD3E-73E6154572DD"), throwOnError: true)!)!;
        scheduler.Connect();
        dynamic folder = scheduler.GetFolder("\\");
        dynamic task = folder.RegisterTask(name, xml, CreateOrUpdate, "SYSTEM", null, ServiceAccount, TaskRights(user.Value));
        try
        {
            string rights = task.GetSecurityDescriptor(DaclInformation);
            if (!MayRun(rights, user)) throw new InvalidOperationException($"Windows made the logon task, but you may not run it ({rights})");
        }
        finally { if (!keep) folder.DeleteTask(name, 0); }
    }

    /// <summary>Whether these rights (as Windows writes them, which can name an account by letters) let this user read and run.</summary>
    internal static bool MayRun(string rights, SecurityIdentifier user) =>
        new RawSecurityDescriptor(rights).DiscretionaryAcl is { } acl
        && acl.OfType<CommonAce>().Any(a => a.AceType == AceType.AccessAllowed && a.SecurityIdentifier == user && (a.AccessMask & 0x1200A9) == 0x1200A9);

    /// <summary>
    /// Starts the installed GearTray through its logon task and waits until it's there. The task only starts the step that
    /// starts GearTray, so that Windows ran it doesn't say that GearTray runs.
    /// </summary>
    public static bool StartInstalled()
    {
        if (!RunStartupTask()) return false;
        for (int i = 0; i < 100; i++)
        {
            if (UI.DeviceChangeWindow.IsRunning()) return true;
            Thread.Sleep(250);
        }
        return false;
    }

    public static string NotStartedNote =>
        $"GearTray couldn't be started with admin rights. {Path.Combine(DataDir, "log.txt")} may say why.";

    public static void UninstallStartupTask()
    {
        int code = RunSchtasks($"/Delete /TN \"{TaskName}\" /F", out string output);
        if (code != 0 && StartupTaskExists()) throw new InvalidOperationException($"schtasks failed ({code}): {output}");
    }

    /// <summary>
    /// The machine-wide half of uninstalling (must run elevated): stops the running GearTray, then removes the
    /// logon task, the Start menu shortcut, the Installed apps entry and the files in Program Files, and the Data
    /// folder in there if <paramref name="deleteData"/>. A file that is still in use (GearTray.exe, which the
    /// uninstaller itself runs from) is renamed and left for Windows to delete at the next restart, together with
    /// the then empty folder. Returns true when that happened. %APPDATA%\GearTray is not touched here: deleting in a
    /// folder every program of the user can change is the non-elevated half's job, with the user's own rights.
    /// </summary>
    public static bool UninstallMachineWide(bool deleteData)
    {
        // Logs only when something goes wrong: every log line would (re)create the Data folder.
        if (!UI.DeviceChangeWindow.AskRunningInstanceToExit(10_000)) Log.Warn("The running GearTray didn't exit when asked");
        try { FpsCounter.StopLeftoverSession(); } catch (Exception) { } // its FPS trace, if it was left running
        try { WindowsShortcutSettings.Apply(_ => false); } // Windows' shortcut settings back as they were, if GearTray turned them off
        catch (Exception ex) { Log.Warn("Windows shortcut settings: " + ex.Message); }
        if (StartupTaskExists()) UninstallStartupTask();
        try { File.Delete(StartMenuShortcut); } catch (Exception ex) { Log.Warn("Start menu shortcut: " + ex.Message); }
        using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            hklm.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);

        bool afterRestart = false;
        if (Directory.Exists(InstallDir))
        {
            // Only administrators can create anything in this folder, so walking and deleting it is safe. A snapshot,
            // not a live enumeration: the renamed leftover below must not come up again as a new entry.
            foreach (var entry in new DirectoryInfo(InstallDir).GetFileSystemInfos())
            {
                if (!deleteData && string.Equals(entry.FullName, DataDir, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (entry is DirectoryInfo dir) dir.Delete(recursive: true);
                    else entry.Delete();
                }
                catch (Exception ex) when (entry is FileInfo && ex is IOException or UnauthorizedAccessException)
                {
                    // In use. A running exe can't be deleted but can be renamed: the leftover gets a name of its own,
                    // so a GearTray installed again before the restart isn't deleted with it (the folder then isn't
                    // empty at the restart and stays).
                    string leftover = Path.Combine(InstallDir, $"{entry.Name}.{Guid.NewGuid():N}.old");
                    File.Move(entry.FullName, leftover);
                    if (!MoveFileExW(leftover, null, MOVEFILE_DELAY_UNTIL_REBOOT))
                        throw new IOException($"Couldn't remove {entry.FullName}: {ex.Message}", ex);
                    afterRestart = true;
                }
            }
            if (!Directory.EnumerateFileSystemEntries(InstallDir).Any()) Directory.Delete(InstallDir);
            else if (afterRestart) MoveFileExW(InstallDir, null, MOVEFILE_DELAY_UNTIL_REBOOT); // after the file's entry
        }
        return afterRestart;
    }

    public static bool IsInstalledExe(string path) =>
        string.Equals(Path.GetFullPath(path), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

    private static string StartMenuShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "GearTray.lnk");

    /// <summary>The entry in Settings > Apps > Installed apps (and Control Panel's Programs and Features).</summary>
    private static void RegisterUninstallEntry()
    {
        string version = FileVersionInfo.GetVersionInfo(InstalledExe).ProductVersion?.Split('+')[0] ?? ""; // an update may have put the one before back
        long sizeKb = new DirectoryInfo(InstallDir).EnumerateFiles().Sum(f => f.Length) / 1024;
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hklm.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "GearTray");
        key.SetValue("DisplayVersion", version);
        key.SetValue("Publisher", "Jonas Henriksen");
        key.SetValue("DisplayIcon", InstalledExe + ",0");
        key.SetValue("InstallLocation", InstallDir);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        key.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
        key.SetValue("EstimatedSize", (int)Math.Min(sizeKb, int.MaxValue), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    private static void CreateStartMenuShortcut(string target)
    {
        try
        {
            string lnk = StartMenuShortcut;
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic link = shell.CreateShortcut(lnk);
            link.TargetPath = target;
            link.WorkingDirectory = Path.GetDirectoryName(target);
            link.Description = "Battery, settings and lighting for your mouse, keyboard and headset";
            link.Save();
        }
        catch (Exception ex) { Log.Warn("Start menu shortcut: " + ex.Message); }
    }

    private static string Escape(string s) => System.Security.SecurityElement.Escape(s) ?? s;

    private static int RunSchtasks(string args, out string output)
    {
        // Full path: a bare "schtasks.exe" is looked up in the exe's folder and the current folder before System32.
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode;
    }
}
