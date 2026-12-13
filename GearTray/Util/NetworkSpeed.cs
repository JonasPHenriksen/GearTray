using System.Diagnostics;
using System.Net.NetworkInformation;

namespace GearTray.Util;

/// <summary>
/// Download and upload speed in MB/s (10⁶ bytes), from Windows' own counters of the network adapters that have a
/// default gateway (the ones that reach the internet; virtual and loopback adapters would count traffic twice).
/// Listing the adapters is the slow part (a few ms), so the list is kept and made again only every 30 seconds or when
/// Windows reports an address change; each reading then only asks those adapters for their byte counters.
/// Each adapter's counters are followed on their own: an adapter that drops out of the list (around sleep) and comes
/// back counts only from its next reading on, never its whole total since Windows started as one second's traffic,
/// which before 0.19.2 showed as a spike of gigabytes in the first minute after almost every wake.
/// Call from one thread at a time, about once a second.
/// </summary>
public static class NetworkSpeed
{
    private static readonly Dictionary<string, (long Received, long Sent)> _last = [];
    private static long _at;
    private static double? _down, _up;
    private static NetworkInterface[] _nics = [];
    private static double _linkMbs;
    private static long _listedAt;
    private static volatile bool _changed = true;
    private static bool _watching;

    public static (double? Down, double? Up) Read()
    {
        long now = Stopwatch.GetTimestamp();
        double seconds = _at == 0 ? 0 : (now - _at) / (double)Stopwatch.Frequency;
        if (_at != 0 && seconds < 0.5) return (_down, _up);
        long received = 0, sent = 0;
        try
        {
            if (_changed || now - _listedAt > 30 * Stopwatch.Frequency) List(now);
            foreach (var nic in _nics)
            {
                var stats = nic.GetIPStatistics();
                long r = stats.BytesReceived, s = stats.BytesSent;
                // Only what this adapter counted since its own last reading. A counter that went back (a reset, or a
                // driver answering 0 while it wakes up) adds nothing and isn't trusted as a starting point either: the
                // next reading starts the count again, so a total that comes back can't count as traffic.
                if (!_last.TryGetValue(nic.Id, out var before)) _last[nic.Id] = (r, s);
                else if (r >= before.Received && s >= before.Sent)
                {
                    received += r - before.Received;
                    sent += s - before.Sent;
                    _last[nic.Id] = (r, s);
                }
                else _last.Remove(nic.Id);
            }
        }
        catch (NetworkInformationException) { _changed = true; return (_down, _up); }

        if (_at != 0)
        {
            double down = received / seconds / 1e6, up = sent / seconds / 1e6;
            bool sane = NetSane.Mbs(down, _linkMbs) && NetSane.Mbs(up, _linkMbs);
            (_down, _up) = sane ? ((double?)down, (double?)up) : (null, null);
        }
        _at = now;
        return (_down, _up);
    }

    /// <summary>The link speed of the adapters that reach the internet now, in MB/s (0 = unknown): for --history-repair.</summary>
    public static double CurrentLinkMbs()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                            && n.GetIPProperties().GatewayAddresses.Count > 0)
                .Sum(n => n.Speed > 0 ? n.Speed / 8e6 : 0);
        }
        catch (NetworkInformationException) { return 0; }
    }

    private static void List(long now)
    {
        if (!_watching)
        {
            _watching = true;
            NetworkChange.NetworkAddressChanged += (_, _) => _changed = true;
        }
        _changed = false;
        _listedAt = now;
        _nics = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                        && n.GetIPProperties().GatewayAddresses.Count > 0)
            .ToArray();
        // An adapter that left the list starts again from its next reading if it comes back.
        foreach (var gone in _last.Keys.Where(id => !_nics.Any(n => n.Id == id)).ToList()) _last.Remove(gone);
        _linkMbs = _nics.Sum(n => n.Speed > 0 ? n.Speed / 8e6 : 0);
    }
}

/// <summary>
/// What a network reading can really be: no faster than the adapters' links allow (with room to spare for timing and
/// adapters that report a nominal speed), and never below 10 Gbit/s, so only garbage is turned away. Used when reading
/// and when repairing history rows recorded before the check.
/// </summary>
public static class NetSane
{
    public static double MaxMbs(double linkMbs) => Math.Max(linkMbs * 1.5, 1250);
    public static bool Mbs(double v, double linkMbs) => v >= 0 && v <= MaxMbs(linkMbs);
}
