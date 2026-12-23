using System.Runtime.InteropServices;
using GearTray.Util;

namespace GearTray.Effects;

/// <summary>
/// Peak level of the default playback device (whatever you hear, e.g. the headset), read from the Windows
/// Core Audio meter. No audio is recorded; this is the same number the volume mixer's green bar shows.
/// </summary>
internal sealed class AudioMeter : IDisposable
{
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        int GetPeakValue(out float peak);
        int GetMeteringChannelCount(out int count);
        int GetChannelsPeakValues(int count, [MarshalAs(UnmanagedType.LPArray), Out] float[] values);
    }

    private IAudioMeterInformation? _meter;
    private DateTime _nextReopen, _openedAt;

    /// <summary>Why the last reading didn't work, or null when it did (a silent device reads fine).</summary>
    public Exception? Problem { get; private set; }

    /// <summary>Left and right peak (0–1). Returns (0, 0) when nothing is playing or no device is available.</summary>
    public (float Left, float Right) Read()
    {
        try
        {
            // Re-open now and then so a change of default device (headset off → speakers) is followed.
            if (_meter is not null && DateTime.UtcNow - _openedAt > TimeSpan.FromSeconds(10)) _meter = null;
            if (_meter is null)
            {
                if (DateTime.UtcNow < _nextReopen) return (0, 0);
                _nextReopen = DateTime.UtcNow.AddSeconds(3);
                Marshal.ThrowExceptionForHR(CoreAudio.Enumerator().GetDefaultAudioEndpoint(CoreAudio.Render, CoreAudio.Multimedia, out var device));
                var iid = typeof(IAudioMeterInformation).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, out var meter));
                _meter = (IAudioMeterInformation)meter;
                _openedAt = DateTime.UtcNow;
            }
            Problem = null;
            _meter.GetMeteringChannelCount(out int channels);
            if (channels >= 2)
            {
                var v = new float[channels];
                _meter.GetChannelsPeakValues(channels, v);
                return (v[0], v[1]);
            }
            _meter.GetPeakValue(out float p);
            return (p, p);
        }
        catch (Exception ex)
        {
            Problem = ex;
            // Default device changed or went away: open it again shortly.
            _meter = null;
            return (0, 0);
        }
    }

    public void Dispose() => _meter = null;
}
