using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace GearTray.Util;

/// <summary>
/// "--start-for SID", what the logon task runs: starts GearTray for that user with admin rights and environment
/// variables no program of the user can have touched.
///
/// Why: .NET acts on environment variables before any of GearTray's code runs, and some name a library to load
/// (CORECLR_PROFILER_PATH, DOTNET_GCPath) or a file to write. Any program can set variables for the user it runs as,
/// without admin rights, and Windows hands those to everything started for that user, a logon task with admin rights
/// included. So the task runs this step as Windows' SYSTEM account, whose variables only administrators can change. It
/// starts GearTray in the user's session with the user's own administrator token, as the task itself used to, but with
/// the few variables below, each from a place only administrators can change, and nothing else: a list of what's
/// allowed, not of what's dangerous, so a variable a later .NET acts on isn't let through either.
///
/// It runs for a moment at sign-in (and when GearTray is started by hand), takes nothing from the user but who they are,
/// and starts only the installed GearTray.exe, always the same way.
/// </summary>
internal static unsafe class CleanStart
{
    public const string Command = "--start-for";

    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_SESSION_INFO { public uint SessionId; public IntPtr WinStationName; public int State; }
    private const int WTSActive = 0;
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSEnumerateSessionsW(IntPtr server, uint reserved, uint version, out WTS_SESSION_INFO* sessions, out uint count);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(void* memory);
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint session, out IntPtr token);

    private const int TokenElevationType = 18, TokenLinkedToken = 19, TokenElevationTypeLimited = 3;
    private const uint MAXIMUM_ALLOWED = 0x02000000;
    private const int SecurityImpersonation = 2, TokenPrimary = 1;
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int what, void* info, uint size, out uint needed);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr copy);

    [DllImport("userenv.dll", SetLastError = true)] private static extern bool CreateEnvironmentBlock(out char* block, IntPtr token, bool inherit);
    [DllImport("userenv.dll")] private static extern bool DestroyEnvironmentBlock(char* block);
    [DllImport("userenv.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserProfileDirectoryW(IntPtr token, char* dir, ref uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFO
    {
        public uint cb;
        public IntPtr Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public ushort ShowWindow, Reserved2Size;
        public IntPtr Reserved2, StdInput, StdOutput, StdError;
    }
    [StructLayout(LayoutKind.Sequential)] private struct PROCESS_INFORMATION { public IntPtr Process, Thread; public uint ProcessId, ThreadId; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessAsUserW(IntPtr token, string application, char* commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, char* environment, string directory, STARTUPINFO* startup, out PROCESS_INFORMATION process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x400, BELOW_NORMAL_PRIORITY_CLASS = 0x4000, CREATE_BREAKAWAY_FROM_JOB = 0x01000000;
    private const int ERROR_ACCESS_DENIED = 5;

    /// <summary>Exit codes: 0 started, 1 couldn't be started (the log says why), 2 not for running by hand.</summary>
    public static int Run(string? user)
    {
        using (var me = WindowsIdentity.GetCurrent())
            if (!me.IsSystem)
            {
                Console.WriteLine($"{Command} is what GearTray's logon task runs, as Windows' SYSTEM account. To start GearTray, open it from the Start menu.");
                return 2;
            }
        try
        {
            var sid = new SecurityIdentifier(user ?? "");
            // The session is there when the task runs. A few tries all the same: at a sign-in much happens at once.
            for (int attempt = 0; attempt < 20; attempt++)
            {
                if (attempt > 0) Thread.Sleep(1000);
                IntPtr token = SignedInToken(sid);
                if (token == IntPtr.Zero) continue;
                try { Start(token, sid); return 0; }
                finally { CloseHandle(token); }
            }
            Log.Warn("Clean start: the user GearTray was installed for isn't signed in"
                     + (_tokenError == 0 ? "" : $", or Windows doesn't say so: {new Win32Exception(_tokenError).Message} ({_tokenError})"));
        }
        catch (Exception ex) { Log.Error("Clean start: GearTray couldn't be started", ex); }
        return 1;
    }

    private const int ERROR_NO_TOKEN = 1008;
    private static int _tokenError;

    /// <summary>The user's token from the session they're signed in to (the one in use, if there are several), or zero.</summary>
    private static IntPtr SignedInToken(SecurityIdentifier user)
    {
        if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out var sessions, out uint count)) throw new Win32Exception();
        IntPtr found = IntPtr.Zero;
        try
        {
            for (uint i = 0; i < count; i++)
            {
                bool active = sessions[i].State == WTSActive;
                if (found != IntPtr.Zero && !active) continue;
                if (!WTSQueryUserToken(sessions[i].SessionId, out IntPtr token))
                {
                    // Nobody signed in to it (session 0 never has anybody); any other reason is worth telling.
                    int error = Marshal.GetLastPInvokeError();
                    if (error != ERROR_NO_TOKEN && sessions[i].SessionId != 0) _tokenError = error;
                    continue;
                }
                bool theirs;
                using (var identity = new WindowsIdentity(token)) theirs = identity.User == user; // works on a copy of the token
                if (!theirs) { CloseHandle(token); continue; }
                if (found != IntPtr.Zero) CloseHandle(found);
                found = token;
                if (active) break;
            }
        }
        finally { WTSFreeMemory(sessions); }
        return found;
    }

    private static void Start(IntPtr signedIn, SecurityIdentifier sid)
    {
        // An administrator is signed in with two tokens: the everyday one without admin rights (which the session has) and,
        // linked to it, the one with them. Somebody without admin rights has only the first: GearTray then runs without
        // them, as it did when the task was the user's own ("highest available").
        int type;
        if (!GetTokenInformation(signedIn, TokenElevationType, &type, sizeof(int), out _)) throw new Win32Exception();
        IntPtr linked = IntPtr.Zero, token = IntPtr.Zero;
        try
        {
            if (type == TokenElevationTypeLimited && !GetTokenInformation(signedIn, TokenLinkedToken, &linked, (uint)sizeof(IntPtr), out _)) throw new Win32Exception();
            if (!DuplicateTokenEx(linked != IntPtr.Zero ? linked : signedIn, MAXIMUM_ALLOWED, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out token)) throw new Win32Exception();

            uint size = 1024;
            char* dir = stackalloc char[(int)size];
            if (!GetUserProfileDirectoryW(signedIn, dir, ref size)) throw new Win32Exception();
            string profile = new(dir);
            string[] name = sid.Translate(typeof(NTAccount)).Value.Split('\\', 2); // DOMAIN\user

            var environment = Variables(Machine(), profile, name[^1], name.Length > 1 ? name[0] : "");

            string exe = Elevation.InstalledExe;
            fixed (char* desktop = @"winsta0\default", block = Block(environment))
            {
                var startup = new STARTUPINFO { cb = (uint)sizeof(STARTUPINFO), Desktop = (IntPtr)desktop };
                // Below normal, as the Task Scheduler starts its programs (and started GearTray): games come first. Out of
                // the task's job where that's allowed, so nothing done to the finished task reaches GearTray.
                const uint flags = CREATE_UNICODE_ENVIRONMENT | BELOW_NORMAL_PRIORITY_CLASS;
                int error = Create(token, exe, flags | CREATE_BREAKAWAY_FROM_JOB, block, &startup);
                if (error == ERROR_ACCESS_DENIED) error = Create(token, exe, flags, block, &startup);
                if (error != 0) throw new Win32Exception(error);
            }
        }
        finally
        {

            if (token != IntPtr.Zero) CloseHandle(token);
            if (linked != IntPtr.Zero) CloseHandle(linked);
        }
    }

    /// <summary>One try at starting it; 0, or Windows' error. Windows may write into the command line, so each try gets its own.</summary>
    private static int Create(IntPtr token, string exe, uint flags, char* environment, STARTUPINFO* startup)
    {
        fixed (char* line = $"\"{exe}\" --startup\0".ToCharArray())
        {
            if (!CreateProcessAsUserW(token, exe, line, IntPtr.Zero, IntPtr.Zero, false, flags, environment, Path.GetDirectoryName(exe)!, startup, out var process))
                return Marshal.GetLastPInvokeError();
            CloseHandle(process.Thread);
            CloseHandle(process.Process);
            return 0;
        }
    }

    // ---------- the environment ----------

    /// <summary>The PC's own variables, without any user's.</summary>
    internal static Dictionary<string, string> Machine()
    {
        if (!CreateEnvironmentBlock(out char* block, IntPtr.Zero, false)) throw new Win32Exception();
        try { return Read(block); }
        finally { DestroyEnvironmentBlock(block); }
    }

    /// <summary>What GearTray gets of the PC's own variables: where Windows and the shared folders are, and what CPU this is.</summary>
    private static readonly string[] FromMachine =
    [
        "ALLUSERSPROFILE", "CommonProgramFiles", "CommonProgramFiles(x86)", "CommonProgramW6432", "COMPUTERNAME", "ComSpec", "NUMBER_OF_PROCESSORS",
        "OS", "PATHEXT", "PROCESSOR_ARCHITECTURE", "PROCESSOR_IDENTIFIER", "PROCESSOR_LEVEL", "PROCESSOR_REVISION", "ProgramData", "ProgramFiles",
        "ProgramFiles(x86)", "ProgramW6432", "PUBLIC", "SystemDrive", "SystemRoot", "windir",
    ];

    /// <summary>
    /// GearTray's whole environment: the ones above, the user's own folders (worked out from the profile folder, which
    /// Windows keeps where only administrators can change it), and a PATH with Windows' folders only, since Windows also
    /// looks for libraries along it and installers add folders to the PC's PATH that every program can write to.
    /// </summary>
    internal static SortedDictionary<string, string> Variables(IReadOnlyDictionary<string, string> machine, string profile, string user, string domain)
    {
        var all = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase); // CreateProcess wants them sorted like this
        foreach (string name in FromMachine)
            if (machine.TryGetValue(name, out string? value)) all[name] = value;

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows), system = Environment.SystemDirectory;
        all["SystemRoot"] = all["windir"] = windows;
        all["PATH"] = $@"{system};{windows};{system}\Wbem";

        string root = Path.GetPathRoot(profile)?.TrimEnd('\\') ?? "";
        all["USERPROFILE"] = profile;
        all["HOMEDRIVE"] = root;
        all["HOMEPATH"] = profile[root.Length..];
        all["APPDATA"] = Path.Combine(profile, @"AppData\Roaming");
        all["LOCALAPPDATA"] = Path.Combine(profile, @"AppData\Local");
        all["TEMP"] = all["TMP"] = Path.Combine(profile, @"AppData\Local\Temp");
        all["USERNAME"] = user;
        all["USERDOMAIN"] = domain;
        return all;
    }

    /// <summary>Whether this process has only variables Variables() gives (what the log says at the start): the names of the others.</summary>
    internal static List<string> Strangers()
    {
        var known = Variables(new Dictionary<string, string>(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "", "").Keys
            .Concat(FromMachine).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(name => !known.Contains(name)).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>An environment block ("A=1\0B=2\0\0") as names and values.</summary>
    internal static Dictionary<string, string> Read(char* block)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (*block != '\0')
        {
            string entry = new(block);
            block += entry.Length + 1;
            int at = entry.IndexOf('=', 1); // from 1: "=C:=C:\folder" is a drive's current folder, whose name starts with "="
            if (at > 0) all[entry[..at]] = entry[(at + 1)..];
        }
        return all;
    }

    /// <summary>Names and values as an environment block.</summary>
    internal static char[] Block(IEnumerable<KeyValuePair<string, string>> variables) =>
        (string.Concat(variables.Select(v => $"{v.Key}={v.Value}\0")) + "\0").ToCharArray();
}
