using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace GearTray.Util;

/// <summary>
/// Does something with the user's normal rights while GearTray itself has admin rights: writing into a folder that any
/// program of the user can change. With admin rights such a write could be sent somewhere else, by a link put in the
/// folder at the right moment; with normal rights Windows only lets it reach what those programs can change anyway. The
/// rights are the desktop's Explorer's, which runs without admin rights.
/// </summary>
internal static class AsUser
{
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out SafeAccessTokenHandle copy);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, TOKEN_DUPLICATE = 2, TOKEN_IMPERSONATE = 4, TOKEN_QUERY = 8;
    private const int SecurityImpersonation = 2, TokenImpersonation = 2;

    /// <summary>Runs it on this thread, with normal rights. Throws, without running it, when those can't be had.</summary>
    public static void Run(Action action)
    {
        if (!Elevation.IsAdmin) { action(); return; }
        using var token = ExplorerToken();
        using (var user = new WindowsIdentity(token.DangerousGetHandle()))
        using (var me = WindowsIdentity.GetCurrent())
        {
            if (user.User != me.User) throw new InvalidOperationException("the desktop belongs to another account");
            if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)) throw new InvalidOperationException("the desktop has admin rights itself");
        }
        WindowsIdentity.RunImpersonated(token, action);
    }

    private static SafeAccessTokenHandle ExplorerToken()
    {
        IntPtr window = GetShellWindow();
        if (window == IntPtr.Zero) throw new InvalidOperationException("Explorer's desktop isn't running");
        GetWindowThreadProcessId(window, out uint pid);
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) throw new Win32Exception();
        try
        {
            if (!OpenProcessToken(process, TOKEN_DUPLICATE | TOKEN_QUERY, out IntPtr token)) throw new Win32Exception();
            try
            {
                if (!DuplicateTokenEx(token, TOKEN_IMPERSONATE | TOKEN_QUERY | TOKEN_DUPLICATE, IntPtr.Zero, SecurityImpersonation, TokenImpersonation, out var copy))
                    throw new Win32Exception();
                return copy;
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }
}
