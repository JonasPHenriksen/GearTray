using GearTray.Util;

namespace GearTray.UI;

/// <summary>The tray's part in the PC tab: Windows' settings with their way back, and the readings for its hardware list.</summary>
public sealed partial class TrayContext
{
    /// <summary>Windows' own settings, changed from the PC tab only. Each change goes into the history.</summary>
    internal PcSettings Pc { get; private set; } = null!;

    private void StartPc()
    {
        Pc = new PcSettings(Path.Combine(Log.Directory, "pc-settings.json"), text => History.Note("setting", text));
        CreateHdr();
        if (PreviewOnly) return;
        Displays.Switching += Pc.BeforeSwitch;
        Displays.SwitchDone += Pc.AfterSwitch;
    }

    private void StopPc()
    {
        Hdr.Stop(); // first: switching it can bring back a refresh rate
        Displays.Switching -= Pc.BeforeSwitch;
        Displays.SwitchDone -= Pc.AfterSwitch;
        if (!PreviewOnly) Pc.EndTrial(attempts: 5); // here and now: nothing else would, once GearTray has ended
    }

    /// <summary>The screens changed, by GearTray or in Windows: a rate set there counts, and an open PC tab shows them as they are.</summary>
    private void PcScreensChanged() => Task.Run(() => { Hdr.ScreensChanged(); Pc.NoticeRates(); }).ContinueWith(_ => _ui.Post(_ => _form?.OnScreensChanged(), null), TaskScheduler.Default);

    private volatile bool _hardwareShown;

    /// <summary>The PC tab is on show: its hardware list wants a reading every second, also with the history off.</summary>
    internal void ShowHardware(bool on)
    {
        if (PreviewOnly || on == _hardwareShown) return;
        _hardwareShown = on;
        Sampler.Use("pc tab", on);
    }
}
