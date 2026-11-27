using System.Runtime.InteropServices;
using System.Text;
using GearTray.Devices;
using Microsoft.Win32;

namespace GearTray.Util;

/// <summary>
/// The hardware list for the history: Windows build, CPU, motherboard and BIOS version, memory modules and their
/// speed, GPU and driver, monitors, disks, peripherals and their firmware, GearTray's version. Read from what Windows
/// already keeps (the registry, its copy of the SMBIOS tables, NVML, the device list); nothing is sent to the
/// motherboard or any device. No serial numbers.
/// </summary>
public static unsafe class HardwareInventory
{
    [DllImport("kernel32.dll")] private static extern uint GetSystemFirmwareTable(uint provider, uint id, byte* buffer, uint size);
    [DllImport("kernel32.dll")] private static extern bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);

    public static Dictionary<string, string> Collect(IEnumerable<GearDevice> devices)
    {
        var list = new Dictionary<string, string>();
        void Put(string key, string? value) { if (!string.IsNullOrWhiteSpace(value)) list[key] = value.Trim(); }

        Put("Windows", WindowsVersion());
        using (var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
            Put("CPU", $"{cpu?.GetValue("ProcessorNameString")?.ToString()?.Trim()} ({Environment.ProcessorCount} threads)");
        using (var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
        {
            Put("Motherboard", $"{bios?.GetValue("BaseBoardManufacturer")} {bios?.GetValue("BaseBoardProduct")}");
            Put("BIOS", $"{bios?.GetValue("BIOSVersion")} ({bios?.GetValue("BIOSReleaseDate")})");
        }
        if (GetPhysicallyInstalledSystemMemory(out ulong kb)) Put("Memory", $"{kb / 1024 / 1024} GB");
        try { Put("Memory modules", MemoryModules()); }
        catch (Exception ex) { Log.Warn("Memory modules: " + ex.Message); }

        if (PcStats.Describe() is { } gpu)
        {
            Put("GPU", gpu.Name);
            Put("GPU driver", gpu.Driver);
            Put("GPU BIOS", gpu.Vbios);
            if (gpu.PcieMaxWidth is int max) Put("GPU PCIe lanes", $"x{gpu.PcieWidth?.ToString() ?? "?"} (card supports x{max})");
        }
        try { Put("Monitors", string.Join("; ", Displays.List().Select(m => m.Name).Distinct().Order())); }
        catch (Exception ex) { Log.Warn("Monitors: " + ex.Message); }
        try
        {
            foreach (var d in DiskHealth.Read())
                Put($"Disk: {d.Name}", $"{d.Model}, {Math.Round(d.SizeGb)} GB{(d.Drives.Length > 0 ? ", " + d.Drives : "")}");
        }
        catch (Exception ex) { Log.Warn("Disks: " + ex.Message); }
        foreach (var dev in devices.Where(d => d.Connected))
            Put($"Device: {dev.Name}", CleanDetail(dev.Detail) ?? "connected");
        Put("GearTray", Application.ProductVersion);
        return list;
    }

    /// <summary>Device details without what changes from day to day (the onboard profile, the cable).</summary>
    private static string? CleanDetail(string? detail)
    {
        if (detail is null) return null;
        int p = detail.IndexOf(", onboard profile", StringComparison.Ordinal);
        if (p >= 0) detail = detail[..p];
        int via = detail.IndexOf(" (via ", StringComparison.Ordinal);
        if (via >= 0) detail = detail[..via];
        return detail;
    }

    private static string WindowsVersion()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        if (k is null) return Environment.OSVersion.VersionString;
        string build = k.GetValue("CurrentBuild")?.ToString() ?? "";
        string product = k.GetValue("ProductName")?.ToString() ?? "Windows";
        if (int.TryParse(build, out int b) && b >= 22000) product = product.Replace("Windows 10", "Windows 11"); // the registry still says 10
        return $"{product} {k.GetValue("DisplayVersion")} (build {build}.{k.GetValue("UBR")})";
    }

    /// <summary>SMBIOS type 17 (memory device): "2 × 32 GB DDR5 at 5600 MT/s (rated 5600), Kingston KF556C36-32".</summary>
    private static string? MemoryModules()
    {
        const uint RSMB = 0x52534D42;
        uint size = GetSystemFirmwareTable(RSMB, 0, null, 0);
        if (size == 0) return null;
        var buf = new byte[size];
        fixed (byte* p = buf) if (GetSystemFirmwareTable(RSMB, 0, p, size) != size) return null;
        int length = BitConverter.ToInt32(buf, 4);
        var mods = new List<(int Mb, int Rated, int Running, string Type, string Maker, string Part)>();
        int i = 8, end = Math.Min(buf.Length, 8 + length);
        while (i + 4 <= end)
        {
            byte type = buf[i], len = buf[i + 1];
            if (type == 127 || len < 4) break;
            int strings = i + len;
            var texts = new List<string>();
            int j = strings;
            while (j < end)
            {
                int start = j;
                while (j < end && buf[j] != 0) j++;
                if (j == start) break; // empty string: end of the set
                texts.Add(Encoding.ASCII.GetString(buf, start, j - start).Trim());
                j++;
            }
            int next = j + 1;
            if (j == strings) next = strings + 2; // no strings: two zero bytes
            if (type == 17 && len >= 0x1B)
            {
                string Str(int off) => off < len && buf[i + off] is byte n and > 0 && n <= texts.Count ? texts[n - 1] : "";
                int sizeField = BitConverter.ToUInt16(buf, i + 0x0C);
                int mb = sizeField == 0x7FFF && len >= 0x20 ? BitConverter.ToInt32(buf, i + 0x1C)
                    : (sizeField & 0x8000) != 0 ? (sizeField & 0x7FFF) / 1024 : sizeField;
                if (mb > 0 && sizeField != 0xFFFF)
                {
                    int rated = BitConverter.ToUInt16(buf, i + 0x15);
                    int running = len >= 0x22 ? BitConverter.ToUInt16(buf, i + 0x20) : 0;
                    string memType = buf[i + 0x12] switch { 0x1A => "DDR4", 0x22 => "DDR5", 0x18 => "DDR3", 0x23 => "LPDDR5", _ => "" };
                    mods.Add((mb, rated, running, memType, Str(0x17), Str(0x1A)));
                }
            }
            i = next;
        }
        if (mods.Count == 0) return null;
        return string.Join("; ", mods.GroupBy(m => m).Select(g =>
        {
            var m = g.Key;
            // SMBIOS "speed" is the module's standard (JEDEC) speed; running faster means EXPO/XMP is on.
            int mts = m.Running > 0 ? m.Running : m.Rated;
            string speed = mts > 0 ? $"-{mts}" : "";
            string expo = m.Running > m.Rated && m.Rated > 0 ? $" (EXPO/XMP; standard {m.Rated})" : "";
            return $"{g.Count()} × {m.Mb / 1024} GB {m.Type}{speed}{expo}, {m.Maker} {m.Part}".Replace("  ", " ").Trim().TrimEnd(',');
        }));
    }
}
