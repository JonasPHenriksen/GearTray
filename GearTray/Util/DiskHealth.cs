using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GearTray.Util;

/// <summary>One physical disk: model, size, its drive letters and free space, and (NVMe) the drive's own health log.</summary>
public sealed record DiskInfo(string Name, string Model, double SizeGb, double? FreeGb, string Drives, int? TempC, int? WearPct, int? SparePct,
    long? MediaErrors, long? PowerOnHours, long? UnsafeShutdowns)
{
    /// <summary>Its drive letters, each with its own free space.</summary>
    public IReadOnlyList<DriveSpace> Volumes { get; init; } = [];
    /// <summary>NVMe: the spare the maker calls too little, and the drive's own "critical warning" bits.</summary>
    public int? SpareLimitPct { get; init; }
    public int Critical { get; init; }
}

public sealed record DriveSpace(string Letter, double FreeGb, double SizeGb);

/// <summary>Something about a disk worth a notification. Key stays the same for as long as it lasts.</summary>
public sealed record DiskWarning(string Key, string Title, string Text);

/// <summary>
/// Disks through Windows' storage queries (IOCTL_STORAGE_QUERY_PROPERTY): the model, the temperature, and for NVMe
/// drives the SMART/health log page (wear "percentage used", spare, media errors, power-on hours, unsafe shutdowns),
/// the same page CrystalDiskInfo shows. Read-only queries; the health log needs admin rights (null without). No serials.
/// </summary>
public static unsafe class DiskHealth
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, void* input, int inputSize, void* output, int outputSize, out int returned, IntPtr overlapped);

    private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000, FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400, IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
    private const int StorageDeviceProperty = 0, StorageDeviceProtocolSpecificProperty = 50, StorageDeviceTemperatureProperty = 52;

    /// <summary>
    /// What to warn about: a drive with less than 10% and less than 50 GB free, and an NVMe drive that is 90% worn,
    /// short of spare or says itself that something is wrong. A drive warned about before counts as nearly full until it
    /// has 12% or 60 GB free, so one going back and forth over the limit doesn't warn each time.
    /// </summary>
    /// <param name="known">The keys warned about before.</param>
    public static List<DiskWarning> Warnings(IEnumerable<DiskInfo> disks, ICollection<string> known)
    {
        var list = new List<DiskWarning>();
        foreach (var d in disks)
        {
            foreach (var v in d.Volumes)
            {
                string key = $"space {v.Letter}";
                bool before = known.Contains(key);
                // Under 10 GB: a recovery or maker's partition with a letter, full by design.
                if (v.SizeGb < 10 || v.FreeGb >= (before ? 60 : 50) || v.FreeGb >= v.SizeGb * (before ? 0.12 : 0.10)) continue;
                list.Add(new(key, $"{v.Letter} is nearly full", FormattableString.Invariant(
                    $"{v.Letter} has {v.FreeGb:0.#} GB of {v.SizeGb:0} GB free. Windows updates and games need room, and a full SSD gets slow")));
            }
            string which = d.Drives.Length > 0 ? $"{d.Model}, {d.Drives}" : d.Model, id = $"{d.Model} {d.Drives}";
            if (d.WearPct >= 90)
                list.Add(new($"wear {id}", "A disk is nearly worn out", $"{d.Name} ({which}) has used {d.WearPct}% of the writing its maker rated it for. It can go on for longer, but keep a backup and plan to replace it"));
            const int Hot = 2; // its temperature bit comes and goes; running hot isn't what this is about
            int critical = d.Critical & ~Hot;
            if (critical != 0 || (d.SparePct is int spare && d.SpareLimitPct is int limit && limit > 0 && spare < limit))
            {
                string why = (critical & 8) != 0 ? "it only allows reading now"
                    : (critical & 4) != 0 ? "it calls itself unreliable"
                    : (critical & 1) != 0 || critical == 0 ? $"its spare area is down to {d.SparePct}%, less than its maker's limit"
                    : "it reports a fault";
                list.Add(new($"failing {id}", "A disk is failing", $"{d.Name} ({which}): {why}. Back up what matters on it now, and replace it"));
            }
        }
        return list;
    }

    /// <summary>The marks to keep of those known before: the ones that last, and those of a drive that isn't there now.</summary>
    public static List<string> Lasting(IReadOnlyCollection<DiskWarning> now, IReadOnlyCollection<DiskInfo> disks, IEnumerable<string> known)
    {
        bool Here(string key) => key.StartsWith("space ", StringComparison.Ordinal) ? disks.Any(d => d.Volumes.Any(v => key == $"space {v.Letter}"))
            : disks.Any(d => key.EndsWith($" {d.Model} {d.Drives}", StringComparison.Ordinal));
        return [.. known.Where(k => now.Any(w => w.Key == k) || !Here(k))];
    }

    public static List<DiskInfo> Read()
    {
        // Drive letters and free space per disk number.
        var volumes = new Dictionary<int, List<DriveSpace>>();
        var drives = new Dictionary<int, (List<string> Letters, double Free)>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                string letter = d.Name.TrimEnd('\\');
                if (DiskNumber(letter) is not int n) continue;
                if (!drives.TryGetValue(n, out var e)) e = ([], 0);
                var space = new DriveSpace(letter, d.AvailableFreeSpace / 1e9, d.TotalSize / 1e9);
                e.Letters.Add(letter);
                drives[n] = (e.Letters, e.Free + space.FreeGb);
                if (!volumes.TryGetValue(n, out var on)) volumes[n] = on = [];
                on.Add(space);
            }
            catch (Exception) { }
        }

        var list = new List<DiskInfo>();
        byte* geo = stackalloc byte[256];
        for (int n = 0; n < 16; n++)
        {
            using var h = Open($@"\\.\PhysicalDrive{n}", GENERIC_READ | GENERIC_WRITE) ?? Open($@"\\.\PhysicalDrive{n}", 0);
            if (h is null) continue;
            string model = Model(h, out int bus);
            // DISK_GEOMETRY_EX: the 24-byte DISK_GEOMETRY, then DiskSize (needs no read access, unlike GET_LENGTH_INFO).
            long bytes = DeviceIoControl(h, IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 0, geo, 256, out _, IntPtr.Zero) ? *(long*)(geo + 24) : 0;
            var health = bus == 17 ? NvmeHealth(h) : null; // 17 = BusTypeNvme
            int? temp = health?.TempC ?? Temperature(h);
            drives.TryGetValue(n, out var dr);
            list.Add(new DiskInfo($"Disk {n}", model, bytes / 1e9, dr.Letters is null ? null : dr.Free, dr.Letters is null ? "" : string.Join(" ", dr.Letters),
                temp, health?.Wear, health?.Spare, health?.MediaErrors, health?.Hours, health?.Unsafe)
                { Volumes = volumes.GetValueOrDefault(n) ?? [], SpareLimitPct = health?.SpareLimit, Critical = health?.Critical ?? 0 });
        }
        return list;
    }

    private static SafeFileHandle? Open(string path, uint access)
    {
        var h = CreateFileW(path, access, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (!h.IsInvalid) return h;
        h.Dispose();
        return null;
    }

    private static int? DiskNumber(string letter)
    {
        using var h = Open($@"\\.\{letter}", 0);
        if (h is null) return null;
        byte* buf = stackalloc byte[256];
        if (!DeviceIoControl(h, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 0, buf, 256, out _, IntPtr.Zero)) return null;
        return *(uint*)buf > 0 ? (int)*(uint*)(buf + 8) : null; // NumberOfDiskExtents, then DISK_EXTENT.DiskNumber at 8
    }

    private static string Model(SafeFileHandle h, out int bus)
    {
        bus = 0;
        int* query = stackalloc int[3];
        query[0] = StorageDeviceProperty; query[1] = 0;
        byte* buf = stackalloc byte[1024];
        if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, query, 12, buf, 1024, out int got, IntPtr.Zero)) return "unknown";
        string Text(int offsetField)
        {
            int off = *(int*)(buf + offsetField);
            if (off <= 0 || off >= got) return "";
            int end = off;
            while (end < got && buf[end] != 0) end++;
            return Encoding.ASCII.GetString(buf + off, end - off).Trim();
        }
        bus = *(int*)(buf + 28);
        string vendor = Text(12), product = Text(16);
        return (vendor.Length > 0 && !product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? vendor + " " + product : product).Trim();
    }

    private static int? Temperature(SafeFileHandle h)
    {
        int* query = stackalloc int[3];
        query[0] = StorageDeviceTemperatureProperty; query[1] = 0;
        byte* buf = stackalloc byte[256];
        if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, query, 12, buf, 256, out int got, IntPtr.Zero) || got < 40) return null;
        if (*(ushort*)(buf + 12) == 0) return null; // InfoCount
        short t = *(short*)(buf + 26);              // TemperatureInfo[0].Temperature (°C)
        return t is > -50 and < 150 ? t : null;
    }

    private sealed record Health(int? TempC, int Wear, int Spare, int SpareLimit, int Critical, long MediaErrors, long Hours, long Unsafe);

    /// <summary>NVMe log page 2 (SMART / health information) through StorageDeviceProtocolSpecificProperty.</summary>
    private static Health? NvmeHealth(SafeFileHandle h)
    {
        const int specific = 40, log = 512, size = 8 + specific + log;
        byte* buf = stackalloc byte[size];
        new Span<byte>(buf, size).Clear();
        int* q = (int*)buf;
        q[0] = StorageDeviceProtocolSpecificProperty; q[1] = 0;  // PropertyStandardQuery
        int* data = (int*)(buf + 8);                            // STORAGE_PROTOCOL_SPECIFIC_DATA
        data[0] = 3;          // ProtocolTypeNvme
        data[1] = 2;          // NVMeDataTypeLogPage
        data[2] = 2;          // NVME_LOG_PAGE_HEALTH_INFO
        data[3] = 0;
        data[4] = specific;   // ProtocolDataOffset
        data[5] = log;        // ProtocolDataLength
        if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, buf, size, buf, size, out int got, IntPtr.Zero)) return null;
        // STORAGE_PROTOCOL_DATA_DESCRIPTOR: Version, Size, then the specific data, whose ProtocolDataOffset counts from itself.
        int offset = *(int*)(buf + 8 + 16);
        if (offset < specific || 8 + offset + 176 > Math.Min(got, size)) return null;
        byte* p = buf + 8 + offset;
        int kelvin = *(ushort*)(p + 1);
        long Long(int off) => (long)Math.Min(*(ulong*)(p + off), long.MaxValue); // the low 8 of 16 bytes
        // Byte 0: critical warning bits (1 spare low, 2 temperature, 4 unreliable, 8 read-only, 16 and up others), 3: spare,
        // 4: the spare's limit, 5: percentage used.
        return new Health(kelvin > 200 ? kelvin - 273 : null, p[5], p[3], p[4], p[0], Long(160), Long(128), Long(144));
    }
}
