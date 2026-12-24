using GearTray.Input;
using GearTray.Util;

namespace GearTray.UI;

/// <summary>The tray's part in HDR (see GameHdr): the two menu items, the notification about a game without it, and the look-ups.</summary>
public sealed partial class TrayContext
{
    /// <summary>HDR on for games, off on the desktop.</summary>
    internal GameHdr Hdr { get; private set; } = null!;

    private void CreateHdr()
    {
        Hdr = new GameHdr(Path.Combine(Log.Directory, "hdr-games.json"),
            path => GameDetector.IsGamePath(path, Settings.KeyboardFeatures.ExtraGames, Settings.KeyboardFeatures.IgnoredApps),
            path => GameDetector.IsNoGame(path, Settings.KeyboardFeatures.IgnoredApps), readOnly: PreviewOnly);
        if (PreviewOnly) return;
        Hdr.Changed += () => _ui.Post(_ => _form?.OnHdrChanged(), null);
        Hdr.Switched += () => { if (!Pc.Trying) Pc.AfterSwitch(); };
        Hdr.RanWithout += game => _ui.Post(_ => ShowAlert($"{game.Name} ran without HDR",
            "Its store doesn't say that it has HDR, so GearTray left it off. If you've seen an HDR option in the game, tick it on the PC tab. Click to open it.", tab: "pc.hdr"), null);
    }

    /// <summary>Every minute, off this thread: there's a file to write after each answer.</summary>
    private void LookUpHdr()
    {
        if (!PreviewOnly && !_exiting) Task.Run(() => Hdr.LookUpAsync(DateTime.Now));
    }

    private void AddHdrToMenu()
    {
        var now = Hdr.Now;
        if (PreviewOnly || !now.Screen || !Shown("pc", "hdr")) return;
        var game = new ToolStripMenuItem(now.Game is null ? "HDR for the next game" : $"HDR for {now.Game.Replace("&", "&&")}")
        {
            Checked = now.Next || now.GameWants,
            ToolTipText = now.Game is null ? "HDR comes on now and goes off when the game has ended, or after five minutes if none was started." : "Only for this time. The PC tab has a tick for each game.",
        };
        game.Click += (_, _) => Hdr.ToggleNext();
        var video = new ToolStripMenuItem("HDR for this video")
        {
            Checked = now.Video,
            ToolTipText = "HDR comes on now: then reload the page (F5). " + (Elevation.IsAdmin ? "It goes off when no video has played for five minutes, or its program was closed."
                : "Without admin rights GearTray can't see when the video ends: click again to switch it off."),
        };
        video.Click += (_, _) =>
        {
            Hdr.ToggleVideo();
            if (!now.Video && Hdr.FirstVideo())
                ShowBalloon(10_000, "HDR is on for your video", "Now reload the page (F5): YouTube only looks for HDR when it opens.", ToolTipIcon.Info);
        };
        _menu.Items.Add(game);
        _menu.Items.Add(video);
    }

    private string HdrStatus() => Hdr.Now switch
    {
        { Screen: false } => "not on the main screen (it has none, or isn't ticked on the PC tab)",
        { Reason.Length: > 0, Problem: { } problem } s => $"wanted for {s.Reason}, but it couldn't be switched on: {problem}",
        { Reason.Length: > 0 } s => $"on for {s.Reason}",
        { Automatic: true } => "off, and on by itself for the games ticked on the PC tab",
        _ => "not switched by GearTray",
    };
}
