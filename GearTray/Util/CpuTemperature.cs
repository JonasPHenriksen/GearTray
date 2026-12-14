using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace GearTray.Util;

/// <summary>
/// CPU temperature (Tctl) of AMD Ryzen CPUs (Zen, families 17h–1Ah) through the PawnIO driver when it's installed:
/// the signed AMDFamily17 module (kept next to GearTray.exe) reads the CPU's SMN thermal register 0x59800, decoded as
/// LibreHardwareMonitor and Linux's k10temp do (0.125 °C steps, −49 °C when the range bit is set). Reads take the
/// "Global\Access_PCI" mutex that hardware monitors share. Needs admin rights. Null when PawnIO, the module or an
/// AMD Zen CPU is missing. Call from one thread at a time.
/// </summary>
public static unsafe class CpuTemperature
{
    private const uint SmnThmTconCurTmp = 0x00059800;
    private const string ModuleFile = "AMDFamily17.bin";

    // Set up on first use; while that fails for a reason that can change (PawnIO not installed or not started yet,
    // the module missing), tried again every 5 minutes. A CPU that isn't AMD Zen is not tried again.
    private static long _retryAt;
    private static bool _permanent;
    private static int _readFailures;
    private static IntPtr _handle, _dll;
    private static delegate* unmanaged[Stdcall]<IntPtr, int> _close;
    private static string _status = "not tried";
    private static Mutex? _pciMutex;
    private static delegate* unmanaged[Stdcall]<IntPtr, byte*, ulong*, nuint, ulong*, nuint, nuint*, int> _execute;

    /// <summary>What happened when PawnIO was set up (for the log and --cpu-temp).</summary>
    public static string Status => _status;

    /// <summary>The CPU temperature in °C, or null.</summary>
    public static double? Read() => ReadRaw() is uint raw ? Decode(raw) : null;

    /// <summary>The raw THM_TCON_CUR_TMP register, or null.</summary>
    public static uint? ReadRaw()
    {
        if (!Ready() || !AcquirePci()) return null;
        try
        {
            ulong input = SmnThmTconCurTmp, output = 0;
            nuint returned = 0;
            byte* name = stackalloc byte[32];
            Encoding.ASCII.GetBytes("ioctl_read_smn", new Span<byte>(name, 31));
            int hr = _execute(_handle, name, &input, 1, &output, 1, &returned);
            if (hr >= 0) { _readFailures = 0; return (uint)output; }
            _status = $"SMN read failed (0x{hr:X8})";
            // Failing over and over (the driver was updated or restarted): close it and set it up again.
            if (++_readFailures >= 10)
            {
                Log.Warn($"CPU temperature: {_status} 10 times in a row; opening PawnIO again");
                CloseHandle();
                _retryAt = Environment.TickCount64 + 10_000;
            }
            return null;
        }
        finally { ReleasePci(); }
    }

    public static double Decode(uint raw)
    {
        double t = (raw >> 21) * 0.125;
        if ((raw & 0x80000) != 0 || (raw & 0x30000) == 0x30000) t -= 49; // range select / TJ select
        return t;
    }

    /// <summary>Opens PawnIO and loads the AMD module; while that fails, tries again every 5 minutes.</summary>
    private static bool Ready()
    {
        if (_handle != IntPtr.Zero) return true;
        if (_permanent) return false;
        long now = Environment.TickCount64;
        if (now < _retryAt) return false;
        _retryAt = now + 5 * 60_000;
        bool firstTry = _status == "not tried";
        string module = Path.Combine(AppContext.BaseDirectory, ModuleFile);
        if (!File.Exists(module)) return Fail($"{ModuleFile} isn't next to GearTray.exe", firstTry);
        string lib = Path.Combine(PawnIoDirectory(), "PawnIOLib.dll");
        if (_dll == IntPtr.Zero && (!File.Exists(lib) || !NativeLibrary.TryLoad(lib, out _dll))) return Fail("PawnIO isn't installed", firstTry);
        // Read before PawnIO is opened, so a failure here (the file locked during an update) leaves nothing open.
        byte[] blob;
        try { blob = File.ReadAllBytes(module); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Fail($"{ModuleFile} couldn't be read ({ex.Message})", firstTry); }
        try
        {
            var open = (delegate* unmanaged[Stdcall]<IntPtr*, int>)NativeLibrary.GetExport(_dll, "pawnio_open");
            var load = (delegate* unmanaged[Stdcall]<IntPtr, byte*, nuint, int>)NativeLibrary.GetExport(_dll, "pawnio_load");
            _close = (delegate* unmanaged[Stdcall]<IntPtr, int>)NativeLibrary.GetExport(_dll, "pawnio_close");
            _execute = (delegate* unmanaged[Stdcall]<IntPtr, byte*, ulong*, nuint, ulong*, nuint, nuint*, int>)NativeLibrary.GetExport(_dll, "pawnio_execute");
            IntPtr handle;
            int hr = open(&handle);
            if (hr < 0) return Fail($"PawnIO didn't open (0x{hr:X8})", firstTry);
            bool kept = false;
            try
            {
                fixed (byte* b = blob) hr = load(handle, b, (nuint)blob.Length);
                if (hr < 0)
                {
                    _permanent = true;
                    return Fail($"the AMD module didn't load (0x{hr:X8}; not an AMD Zen CPU?)", true);
                }
                _handle = handle; // kept open: the module stays loaded until GearTray exits
                kept = true;
            }
            finally
            {
                if (!kept) _close(handle); // whatever failed after open, the handle isn't leaked
            }
            _readFailures = 0;
            _status = "ready";
            Log.Info("CPU temperature: PawnIO ready");
            return true;
        }
        catch (EntryPointNotFoundException ex)
        {
            _permanent = true;
            return Fail("PawnIOLib is missing a function: " + ex.Message, true);
        }
    }

    /// <summary>Diagnostics (--recovery-test): close PawnIO as if it had failed; the next read opens it again.</summary>
    public static void SimulateLoss()
    {
        CloseHandle();
        _retryAt = 0;
    }

    private static void CloseHandle()
    {
        if (_handle != IntPtr.Zero && _close != null)
            try { _close(_handle); } catch (Exception) { }
        _handle = IntPtr.Zero;
    }

    /// <summary>Notes why it failed; logged on the first try and whenever the reason changes (not every 5 minutes).</summary>
    private static bool Fail(string why, bool log)
    {
        if (log || why != _status) Log.Info("CPU temperature unavailable: " + why + (_permanent ? "" : "; trying again every 5 minutes"));
        _status = why;
        return false;
    }

    /// <summary>PawnIO's install folder from its uninstall entry, else Program Files\PawnIO.</summary>
    private static string PawnIoDirectory()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            if (key?.GetValue("InstallLocation") is string dir && dir.Trim().Length > 0) return dir.Trim().Trim('"');
        }
        catch (Exception) { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO");
    }

    /// <summary>The PCI configuration lock shared by hardware monitors (SMN reads go through PCI config space).</summary>
    private static bool AcquirePci()
    {
        try
        {
            _pciMutex ??= new Mutex(false, @"Global\Access_PCI");
            return _pciMutex.WaitOne(10);
        }
        catch (AbandonedMutexException) { return true; } // its last owner died; we hold it now
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { return false; }
    }

    private static void ReleasePci()
    {
        try { _pciMutex?.ReleaseMutex(); }
        catch (ApplicationException) { } // not held (the wait timed out)
    }
}
