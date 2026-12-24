namespace GearTray.Util;

/// <summary>A game on the HDR list (PC tab).</summary>
internal sealed class HdrGame
{
    /// <summary>"steam:1091500", else "path:" and its folder or exe.</summary>
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Every program started from here is this game's; empty when only its exe is known.</summary>
    public string Folder { get; set; } = "";
    public string Exe { get; set; } = "";
    public int? Steam { get; set; }
    /// <summary>Its id in the Microsoft Store.</summary>
    public string? Store { get; set; }
    /// <summary>What the store says: true, HDR is listed; false, it isn't (which doesn't mean the game has none); null, not known.</summary>
    public bool? Listed { get; set; }
    public DateTime? Checked { get; set; }
    /// <summary>What the user chose, or null: then the store's word counts.</summary>
    public bool? Choice { get; set; }
    /// <summary>The user was told that it ran without HDR.</summary>
    public bool Told { get; set; }

    public bool On() => Choice ?? Listed == true;
}

/// <summary>
/// Whether HDR should be on now, and for what: a game that's running, "HDR for the next game", or "HDR for this video".
/// Only decides; GameHdr watches the PC and does the switching. Times are milliseconds from any clock that only goes
/// forward, so the checks can run an evening in no time.
/// </summary>
internal sealed class HdrDecider
{
    /// <summary>How long "HDR for the next game" waits for one.</summary>
    public const int NextWait = 5 * 60_000;
    /// <summary>How long a video may be paused (or not started yet) before HDR goes off.</summary>
    public const int VideoWait = 5 * 60_000;
    /// <summary>After a game's last program ended: a moment, since some start themselves again.</summary>
    public const int Settle = 5_000;
    /// <summary>What ran less than this was a launcher, or the game starting itself anew: its real program gets time to come up.</summary>
    public const int Short = 30_000, LauncherWait = 45_000;
    /// <summary>Steam says it's starting a game: how long its program may take.</summary>
    public const int SteamWait = 60_000;
    /// <summary>A game that ran without HDR for this long is worth a word.</summary>
    public const int WorthTelling = 10 * 60_000;

    public sealed class Session(HdrGame game, long since)
    {
        public HdrGame Game { get; } = game;
        public long Since { get; } = since;
        internal readonly HashSet<uint> Pids = [];
        internal bool Seen;               // a program of it has run, not only Steam's word
        internal long EmptySince = since;
        /// <summary>From the store's word when it started: an answer that comes later counts the next time, not in the middle of the game.</summary>
        internal readonly bool Listed = game.Listed == true;
        /// <summary>Chosen in the tray menu, for this time only.</summary>
        internal bool? Hand;
        internal bool HadHdr;

        internal bool Wants(bool automatic) => Hand ?? (automatic && (Game.Choice ?? Listed));
    }

    private readonly List<Session> _sessions = [];
    private long? _nextUntil;
    private long? _videoQuietSince; // set while "HDR for this video" is on: the last moment something played

    /// <summary>The box on the PC tab: HDR on by itself for the games ticked there.</summary>
    public bool Automatic { get; set; }
    public bool Next => _nextUntil is not null;
    public bool Video => _videoQuietSince is not null;
    /// <summary>The game that started last, or null.</summary>
    public Session? Current => _sessions.LastOrDefault(s => s.Seen) ?? _sessions.LastOrDefault();
    public bool CurrentWants => Current?.Wants(Automatic) == true;
    public bool GameWants => _sessions.Any(s => s.Wants(Automatic));
    /// <summary>Something has to be watched closely now.</summary>
    public bool Busy => Next || Video || _sessions.Count > 0;

    public bool Wanted => Next || Video || GameWants;

    /// <summary>In words, for the log and --status.</summary>
    public string Reason => _sessions.LastOrDefault(s => s.Wants(Automatic)) is { } s ? s.Game.Name : Next ? "the next game" : Video ? "a video" : "";

    /// <summary>A program of this game has started, or runs already.</summary>
    public void Started(HdrGame game, uint pid, long now)
    {
        var s = Of(game, now);
        s.Seen = true;
        s.Pids.Add(pid);
    }

    /// <summary>Steam is starting it; its program comes in a moment.</summary>
    public void Announced(HdrGame game, long now) => Of(game, now);

    private Session Of(HdrGame game, long now)
    {
        var s = _sessions.FirstOrDefault(x => x.Game.Key == game.Key);
        if (s is null) _sessions.Add(s = new Session(game, now));
        if (Next) { s.Hand = true; _nextUntil = null; }
        return s;
    }

    /// <summary>"HDR for the next game", or for the one that's running; again: not any more.</summary>
    public void ToggleNext(long now)
    {
        if (Current is { } s) s.Hand = !s.Wants(Automatic);
        else _nextUntil = Next ? null : now + NextWait;
    }

    public void ToggleVideo(long now) => _videoQuietSince = Video ? null : now;

    /// <param name="playing">Some video plays now.</param>
    /// <param name="closed">The program that played it has ended.</param>
    public void Watched(bool playing, bool closed, long now)
    {
        if (!Video) return;
        if (closed) _videoQuietSince = null;
        else if (playing) _videoQuietSince = now;
    }

    /// <summary>Time has passed. Returns the games that have ended.</summary>
    /// <param name="alive">Whether a process still runs.</param>
    public List<Session> Tick(Func<uint, bool> alive, long now)
    {
        if (_nextUntil <= now) _nextUntil = null;
        if (now - _videoQuietSince >= VideoWait) _videoQuietSince = null;
        foreach (var s in _sessions)
        {
            bool had = s.Pids.Count > 0;
            s.Pids.RemoveWhere(p => !alive(p));
            if (had && s.Pids.Count == 0) s.EmptySince = now;
            s.HadHdr |= s.Wants(Automatic);
        }
        var ended = _sessions.Where(s => s.Pids.Count == 0 && now - s.EmptySince >= (!s.Seen ? SteamWait : s.EmptySince - s.Since < Short ? LauncherWait : Settle)).ToList();
        _sessions.RemoveAll(ended.Contains);
        return ended;
    }

    /// <summary>Whether to say that a game ran without HDR: once, for one that neither the user nor the store has said anything about.</summary>
    public bool Tell(Session ended) => Automatic && !ended.HadHdr && ended.Hand is null && ended.Seen && ended.EmptySince - ended.Since >= WorthTelling
                                       && ended.Game is { Choice: null, Told: false } game && game.Listed != true;
}
