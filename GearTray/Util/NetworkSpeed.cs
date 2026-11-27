using System.Diagnostics;
using System.Net.NetworkInformation;

namespace GearTray.Util;

/// <summary>
/// Download and upload speed in MB/s (10⁶ bytes), from Windows' own counters of the network adapters that have a
/// default gateway (the ones that reach the internet; virtual and loopback adapters would count traffic twice).
/// Listing the adapters is the slow part (a few ms), so the list is kept and made again only every 30 seconds or when
/// Windows reports an address change; each reading then only asks those adapters for their byte counters.
/// Call from one thread at a time, about once a second.
/// </summary>
public static class NetworkSpeed
{
    private static long _received, _sent, _at;
    private static double? _down, _up;
    private static NetworkInterface[] _nics = [];
    private static long _listedAt;
    private static volatile bool _changed = true;
    private static bool _watching;

    public static (double? Down, double? Up) Read()
    {
        long received = 0, sent = 0;
        long now = Stopwatch.GetTimestamp();
        try
        {
            if (_changed || now - _listedAt > 30 * Stopwatch.Frequency) List(now);
            foreach (var nic in _nics)
            {
                var stats = nic.GetIPStatistics();
                received += stats.BytesReceived;
                sent += stats.BytesSent;
            }
        }
        catch (NetworkInformationException) { _changed = true; return (_down, _up); }

        if (_at != 0)
        {
            double seconds = (now - _at) / (double)Stopwatch.Frequency;
            if (seconds < 0.5) return (_down, _up);
            // A changed adapter list can make the totals jump; skip that reading instead of showing a spike.
            if (received >= _received && sent >= _sent)
            {
                _down = (received - _received) / seconds / 1e6;
                _up = (sent - _sent) / seconds / 1e6;
            }
        }
        (_received, _sent, _at) = (received, sent, now);
        return (_down, _up);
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
    }
}
