using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace GearTray.Util;

/// <summary>What GameHdr needs from the PC; the checks have one of their own.</summary>
internal interface IHdrPc
{
    /// <summary>Milliseconds that only go forward.</summary>
    long Now { get; }
    IReadOnlyList<Displays.ScreenInfo> Screens();
    /// <summary>Returns once Windows says it's done; throws when it isn't.</summary>
    void SetHdr(Displays.ScreenInfo screen, bool on);
    IReadOnlyCollection<uint> Processes();
    /// <summary>A process's exe, or null when Windows doesn't say (yet).</summary>
    string? PathOf(uint pid);
    bool Runs(string exe);
    /// <summary>The number of the game Steam says is running, or 0.</summary>
    int SteamRunning();
    /// <summary>The program in front if it fills its screen.</summary>
    (uint Pid, string Path)? WholeScreen();
    /// <summary>The programs keeping the display on (see DisplayRequests); null when that can't be read.</summary>
    Task<string[]?> DisplayHolders();
}

/// <summary>
/// HDR on while a chosen game runs, and off on the desktop. Windows has one switch for a whole screen, and with it on,
/// everything that isn't HDR looks different; so GearTray moves the switch, for the games ticked on the PC tab, or once from the tray menu ("HDR
/// for the next game", "HDR for this video"). HdrDecider says when.
///
/// Some games look for HDR only while they start, so a start has to be seen early: the list of processes is read four
/// times a second (a tenth of a millisecond), and Steam's own note of the game it's starting with it. HDR then stays on until the game
/// has ended, also while another window is in front: each switch makes the screen black for a moment.
///
/// It's the main screen's switch, and which screens still have to be switched off again is written down before they're
/// switched on: after a crash, or a restart in the middle of a game, the next start does it. The games and the choices are in hdr-games.json, next
/// to pc-settings.json and like that not part of the settings file or the backups.
/// </summary>
internal sealed class GameHdr
{
    /// <summary>A screen with HDR that has been seen on this PC.</summary>
    /// <param name="Use">GearTray may switch it. Many screens take HDR and look worse with it, so that's the user's to say.</param>
    public sealed record HdrScreen(string Key, string Name, bool Use);

    private sealed class Saved
    {
        public bool Automatic { get; set; }
        public bool LookUp { get; set; } = true;
        public bool VideoTold { get; set; }
        /// <summary>The screens GearTray has switched to HDR and not back yet.</summary>
        public List<string>? Switched { get; set; } = [];
        public List<HdrGame>? Games { get; set; } = [];
        public List<HdrScreen>? Screens { get; set; } = [];
    }

    /// <summary>How it stands, for the tray menu, the PC tab and --status.</summary>
    /// <param name="Screen">The main screen has HDR, and GearTray may switch it.</param>
    /// <param name="Game">The game that's running, or null.</param>
    /// <param name="GameWants">HDR is meant to be on for it.</param>
    /// <param name="Reason">What HDR is on for; empty: nothing.</param>
    public sealed record State(bool Screen, bool Automatic, bool Next, bool Video, string? Game, bool GameWants, string Reason, string? Problem);

    private const int Interval = 250, GiveUp = 10_000, VideoInterval = 5_000, HoldersInterval = 30_000, LookUpAgainDays = 60;
    /// <summary>What plays video: when one of these keeps the display on, whatever else does (a chat, a game) doesn't count.</summary>
    private static readonly string[] Players = ["firefox.exe", "chrome.exe", "msedge.exe", "brave.exe", "opera.exe", "vivaldi.exe", "vlc.exe", "mpv.exe", "mpc-hc64.exe", "mpc-be64.exe", "PotPlayerMini64.exe", "Microsoft.Media.Player.exe"];

    private readonly string _file;
    private readonly IHdrPc _pc;
    private readonly Func<string, bool> _isGame, _isNoGame;
    private readonly Func<List<HdrGame>> _scan;
    private readonly Func<HdrGame, Task<bool?>> _ask;
    private readonly bool _readOnly;
    private readonly Lock _gate = new();         // the saved data and the decider
    private readonly HdrDecider _decider = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly List<Action<long>> _asked = [];
    private readonly Saved _saved;
    private Thread? _thread;
    private volatile bool _stop;
    private volatile State _state = new(false, false, false, false, null, false, "", null);

    /// <summary>Raised on any thread: State or the list of games has changed.</summary>
    public event Action? Changed;
    /// <summary>Raised on GameHdr's thread: a game ran without HDR, and nobody has said yet whether it should.</summary>
    public event Action<HdrGame>? RanWithout;
    /// <summary>Raised on GameHdr's thread after each switch: Windows may have brought the screen up on another refresh rate.</summary>
    public event Action? Switched;

    /// <param name="isGame">Whether a program (full path) is a game; isNoGame: never one.</param>
    /// <param name="readOnly">Only shows the list (--screenshot): nothing is written, asked or switched.</param>
    public GameHdr(string file, Func<string, bool> isGame, Func<string, bool> isNoGame, bool readOnly = false,
                   IHdrPc? pc = null, Func<List<HdrGame>>? scan = null, Func<HdrGame, Task<bool?>>? ask = null)
    {
        (_file, _isGame, _isNoGame, _readOnly) = (file, isGame, isNoGame, readOnly);
        (_pc, _scan, _ask) = (pc ?? new WindowsPc(), scan ?? InstalledGames.Scan, ask ?? HdrLookup.AskAsync);
        _saved = Load();
        _decider.Automatic = _saved.Automatic;
    }

    public State Now => _state;
    public bool Automatic { get { lock (_gate) return _saved.Automatic; } }
    public bool LookUp { get { lock (_gate) return _saved.LookUp; } }

    /// <summary>The games that are installed, by name: a copy, so it can be shown while the list changes.</summary>
    public List<HdrGame> Games()
    {
        lock (_gate)
            return [.. _saved.Games!.Where(InstalledGames.IsThere).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(g => new HdrGame { Key = g.Key, Name = g.Name, Folder = g.Folder, Exe = g.Exe, Steam = g.Steam, Store = g.Store, Listed = g.Listed, Checked = g.Checked, Choice = g.Choice })];
    }

    // ---------- what the user asks for ----------

    /// <summary>The box on the PC tab. On also means: off on the desktop, from now on. Throws when it can't be saved.</summary>
    public void SetAutomatic(bool on)
    {
        Change(s => s.Automatic = on, s => s.Automatic = !on);
        Ask(_ => { _decider.Automatic = on; _kick = true; if (on) OweMain(); });
    }

    /// <summary>The screens with HDR seen so far.</summary>
    public List<HdrScreen> Screens() { lock (_gate) return [.. _saved.Screens!]; }

    public void UseScreen(string key, bool use)
    {
        void Set(bool to) { int i = _saved.Screens!.FindIndex(s => s.Key == key); if (i >= 0) _saved.Screens[i] = _saved.Screens[i] with { Use = to }; }
        Change(_ => Set(use), _ => Set(!use));
        Ask(_ => { _kick = true; if (_decider.Automatic) OweMain(); });
    }

    public void SetLookUp(bool on)
    {
        Change(s => s.LookUp = on, s => s.LookUp = !on);
        (_askAgainAt, LookUpProblem) = (long.MinValue, null);
    }

    /// <summary>A game's tick. Counts at once, also while it runs.</summary>
    public void Choose(string key, bool on)
    {
        lock (_gate)
        {
            if (_saved.Games!.FirstOrDefault(g => g.Key == key) is not { } game) return;
            bool? before = game.Choice;
            Change(_ => game.Choice = on, _ => game.Choice = before);
        }
        Ask(_ => _kick = true);
    }

    /// <summary>"HDR for the next game", or for the running one; again: not any more.</summary>
    public void ToggleNext() => Ask(now => { _decider.ToggleNext(now); _kick = true; _before = _decider.Next ? [.. _known] : null; });
    public void ToggleVideo() => Ask(now => { _decider.ToggleVideo(now); _kick = true; });

    /// <summary>True once, ever: the hint about reloading the page.</summary>
    public bool FirstVideo()
    {
        lock (_gate)
        {
            if (_saved.VideoTold) return false;
            _saved.VideoTold = true;
            TrySave();
            return true;
        }
    }

    private void Ask(Action<long> what)
    {
        lock (_gate) _asked.Add(what);
        _wake.Set();
    }

    /// <summary>
    /// The screens changed: one that has to be switched off again may be back. It doesn't switch HDR on again: this also comes
    /// when somebody has just switched it off by hand.
    /// </summary>
    public void ScreensChanged() => Ask(_ =>
    {
        // Another main screen, by a screen key say: Windows remembers HDR for each, and it's off on the desktop. (The same one: switched by hand, left alone.)
        string? before = _main;
        if (_decider.Automatic && TryMain() is { } main && main.Key != before) OweMain();
    });

    private void Change(Action<Saved> change, Action<Saved> back)
    {
        lock (_gate)
        {
            change(_saved);
            try { Save(); }
            catch (Exception) { back(_saved); throw; }
        }
    }

    // ---------- the thread ----------

    public void Start()
    {
        if (_readOnly || _thread is not null) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "HDR" };
        _thread.Start();
    }

    /// <summary>GearTray ends: HDR goes off, unless a game is using it. Then the next start switches it off.</summary>
    public void Stop()
    {
        if (_thread is null) return;
        _stop = true;
        _wake.Set();
        if (!_thread.Join(4000)) Log.Warn("HDR: still switching while GearTray ends");
        _thread = null;
    }

    private void Run()
    {
        try { Refresh(); }
        catch (Exception ex) { Log.Error("HDR: looking for games", ex); }
        Ask(_ => { if (_decider.Automatic) OweMain(); }); // off on the desktop, also when Windows started with it on
        int errors = 0;
        while (!_stop)
        {
            int wait;
            try { wait = Step(); errors = 0; }
            catch (Exception ex)
            {
                if (errors++ == 0) Log.Error("HDR", ex); // the same one again isn't logged four times a second
                wait = 5000;
            }
            _wake.WaitOne(wait);
        }
        try { AtExit(); }
        catch (Exception ex) { Log.Warn("HDR at exit: " + ex.Message); }
    }

    internal void AtExit()
    {
        lock (_gate) if (_decider.GameWants) return;
        _nextTry = 0;
        SwitchOff(_pc.Now);
    }

    /// <summary>One look at the PC, and what follows from it. Returns how long nothing needs to be done, in milliseconds (-1: until something is asked).</summary>
    internal int Step()
    {
        long now = _pc.Now;
        List<HdrDecider.Session> ended;
        bool want, kick;
        List<HdrGame> tell;
        lock (_gate)
        {
            var asked = _asked.ToList();
            _asked.Clear();
            if (_decider.Automatic || _decider.Busy || asked.Count > 0) Look(now);
            else { _known.Clear(); _unnamed.Clear(); _steam = null; } // nothing to watch for: the next time starts with what runs by then
            foreach (var what in asked) what(now);
            if (asked.Count > 0) _nextTry = 0;
            if (_decider.Next) WholeScreen(now);
            WatchVideo(now);
            ended = _decider.Tick(_known.Contains, now);
            want = _decider.Wanted;
            kick = _kick;
            _kick = false;
            tell = [.. ended.Where(_decider.Tell).Select(s => s.Game)];
            foreach (var game in tell) game.Told = true;
            if (tell.Count > 0) TrySave();
        }
        if (want && (!_wanted || kick)) (_tryUntil, _nextTry) = (now + GiveUp, 0);
        else if (!want && _wanted) _nextTry = 0;
        _wanted = want;
        if (want) SwitchOn(now); else SwitchOff(now);
        Publish();
        if (_state.Screen) foreach (var game in tell) RanWithout?.Invoke(game);
        lock (_gate) return _decider.Automatic || _decider.Busy ? Interval : _saved.Switched!.Count > 0 && _nextTry != long.MaxValue ? 5000 : -1;
    }

    private void Publish()
    {
        State next;
        lock (_gate)
        {
            var game = _decider.Current;
            next = new State(_hasHdr, _decider.Automatic, _decider.Next, _decider.Video, game?.Game.Name, _decider.CurrentWants, _decider.Reason, _problem);
        }
        if (next == _state) return;
        _state = next;
        Changed?.Invoke();
    }

    // ---------- what runs (on the thread, with the gate held) ----------

    private HashSet<uint> _known = [];
    private readonly Dictionary<uint, int> _unnamed = []; // processes Windows wouldn't name yet, and how often it was asked
    private HashSet<uint>? _before;                       // what ran when "HDR for the next game" was clicked
    private int? _steam;
    private bool _kick;                                   // the user asked for something: switch on also if HDR was wanted already and somebody switched it off since
    private long _wholeAt;

    private void Look(long now)
    {
        var running = _pc.Processes().ToHashSet();
        foreach (uint pid in running)
        {
            int tries = _unnamed.GetValueOrDefault(pid);
            if (_known.Contains(pid) && tries is 0 or >= 4) continue;
            if (_pc.PathOf(pid) is not { } path)
            {
                _unnamed[pid] = tries + 1; // only just being started, or one Windows never names: asked for a second
                continue;
            }
            _unnamed.Remove(pid);
            if (InstalledGames.IsHelper(path) || Match(path) is not { } game) continue;
            bool wanted = _decider.Wanted;
            _decider.Started(game, pid, now);
            if (!wanted && _decider.Wanted) Log.Info($"HDR: {game.Name} has started ({Path.GetFileName(path)})");
        }
        foreach (uint gone in _unnamed.Keys.Where(p => !running.Contains(p)).ToList()) _unnamed.Remove(gone);
        _known = running;

        int steam = _pc.SteamRunning();
        if (steam != _steam && steam > 0 && _steam is not null && ByNumber(steam) is { } starting)
        {
            bool wanted = _decider.Wanted;
            _decider.Announced(starting, now);
            if (!wanted && _decider.Wanted) Log.Info($"HDR: Steam is starting {starting.Name}");
        }
        _steam = steam;
    }

    private HdrGame? ByNumber(int steam)
    {
        HdrGame? Known() => _saved.Games!.FirstOrDefault(g => g.Steam == steam);
        if (Known() is { } game) return game;
        Scan();
        return Known();
    }

    /// <summary>The game this program belongs to; a new one goes on the list.</summary>
    private HdrGame? Match(string path)
    {
        if (_isNoGame(path)) return null;
        HdrGame? Known() => _saved.Games!.FirstOrDefault(g => InstalledGames.Has(g, path));
        if (Known() is { } game) return game;
        if (!_isGame(path)) return null;
        Scan(); // installed since: from its store come its name and number
        if (Known() is { } found) return found;
        _saved.Games!.Add(game = InstalledGames.FromExe(path));
        TrySave();
        Changed?.Invoke();
        return game;
    }

    /// <summary>While "HDR for the next game" waits: a program started since that fills the screen is the one, even if GearTray doesn't know it as a game. It isn't put on the list.</summary>
    private void WholeScreen(long now)
    {
        if (now - _wholeAt < 1000) return;
        _wholeAt = now;
        if (_pc.WholeScreen() is var (pid, path) && _before?.Contains(pid) == false && _known.Contains(pid) && !_isNoGame(path)) _decider.Started(InstalledGames.FromExe(path), pid, now);
    }

    // ---------- the list ----------

    /// <summary>Looks what's installed now.</summary>
    public void Refresh()
    {
        lock (_gate) Scan();
        TryMain();
    }

    private void Scan()
    {
        bool changed = false;
        foreach (var found in _scan())
        {
            if (_isNoGame(found.Folder.Length > 0 ? found.Folder + "\\" : found.Exe)) continue;
            // One found by its running program before its store named it: the same folder.
            if (_saved.Games!.FirstOrDefault(g => g.Key == found.Key || (g.Folder.Length > 0 && g.Folder.Equals(found.Folder, StringComparison.OrdinalIgnoreCase))) is not { } known)
            {
                _saved.Games!.Add(found);
                changed = true;
            }
            else if ((known.Key, known.Name, known.Folder, known.Exe, known.Steam, known.Store) != (found.Key, found.Name, found.Folder, found.Exe, found.Steam, found.Store))
            {
                (known.Key, known.Name, known.Folder, known.Exe, known.Steam, known.Store) = (found.Key, found.Name, found.Folder, found.Exe, found.Steam, found.Store);
                changed = true;
            }
        }
        if (!changed) return;
        TrySave();
        Changed?.Invoke();
    }

    private bool _asking;
    private long _askAgainAt = long.MinValue;

    /// <summary>Why the last look-up didn't work, or null.</summary>
    public string? LookUpProblem { get; private set; }

    /// <summary>
    /// Asks the stores about each game once, one after the other; a game without HDR again after two months, since some get it
    /// later. Only while HDR in games is switched on. Every minute, so games installed meanwhile get their turn.
    /// </summary>
    public async Task LookUpAsync(DateTime now, int pause = 2000)
    {
        List<HdrGame> due;
        lock (_gate)
        {
            if (_asking || _readOnly || !_saved.Automatic || !_saved.LookUp || _pc.Now < _askAgainAt) return;
            due = [.. _saved.Games!.Where(g => (g.Checked is not { } at || at > now || (g.Listed != true && now - at > TimeSpan.FromDays(LookUpAgainDays))) && InstalledGames.IsThere(g))];
            if (due.Count == 0) return;
            _asking = true;
        }
        try
        {
            foreach (var game in due)
            {
                bool? listed = await _ask(game);
                lock (_gate)
                {
                    if (!_saved.LookUp || _stop) return;
                    (game.Listed, game.Checked) = (listed, now);
                    TrySave();
                }
                LookUpProblem = null;
                Log.Info($"HDR: {game.Name}: {listed switch { true => "its store lists HDR", false => "its store doesn't list HDR", _ => "no store knows it" }}");
                Changed?.Invoke();
                if (pause > 0) await Task.Delay(pause); // the stores aren't asked faster than a person clicks
            }
        }
        catch (Exception ex)
        {
            string why = ex is TaskCanceledException ? "the store didn't answer in time" : ex.Message;
            if (why != LookUpProblem) Log.Warn($"HDR: looking up games: {why}. Trying again every hour");
            LookUpProblem = why;
            _askAgainAt = _pc.Now + 3_600_000;
            Changed?.Invoke();
        }
        finally { lock (_gate) _asking = false; }
    }

    // ---------- the video ----------

    private Task<string[]?>? _holders;
    private long _holdersAt, _videoAt;
    private bool _player, _cantTell;
    private HashSet<string>? _playing; // the programs that played it; null: "HDR for this video" is off

    private void WatchVideo(long now)
    {
        if (!_decider.Video) { _playing = null; _holders = null; return; }
        if (_playing is null) { _playing = new(StringComparer.OrdinalIgnoreCase); _player = _cantTell = false; _holdersAt = now - HoldersInterval; _videoAt = now - VideoInterval; }
        if (now - _videoAt < VideoInterval) return;
        _videoAt = now;
        if (_holders is null && now - _holdersAt >= HoldersInterval) { _holdersAt = now; _holders = _pc.DisplayHolders(); }
        if (_holders is { IsCompleted: true } done)
        {
            _holders = null;
            // Can't be read (without admin rights, say): it stays on until it's switched off in the menu. Asked again after ten minutes.
            var all = done.IsCompletedSuccessfully ? done.Result : null;
            _cantTell = all is null;
            if (_cantTell) _holdersAt = now + 20 * HoldersInterval;
            var players = all?.Where(h => Players.Contains(h, StringComparer.OrdinalIgnoreCase)).ToList();
            // Once a player has shown up, only players count: a chat that keeps the display on too doesn't keep HDR on after the video.
            _player |= players is { Count: > 0 };
            var count = _player ? players : all?.ToList();
            if (count is not null) _playing.UnionWith(count);
            _decider.Watched(playing: count is null or { Count: > 0 }, closed: false, now);
        }
        if (_cantTell) _decider.Watched(playing: true, closed: false, now);
        if (_playing.Count > 0 && !_playing.Any(_pc.Runs)) _decider.Watched(playing: false, closed: true, now);
    }

    // ---------- the switch (on the thread, without the gate: it can take a second) ----------

    private bool _wanted, _hasHdr;
    private long? _tryUntil;
    private long _nextTry;
    private string? _problem;

    private string? _main;

    /// <summary>The main screen if it has HDR and GearTray may switch it. A screen with HDR that's new here is noted, and may be.</summary>
    private Displays.ScreenInfo? MainOf(IReadOnlyList<Displays.ScreenInfo> screens)
    {
        lock (_gate)
        {
            var added = screens.Where(s => s.Hdr is not null && _saved.Screens!.All(x => x.Key != s.Key)).ToList();
            _saved.Screens!.AddRange(added.Select(s => new HdrScreen(s.Key, s.Name, true)));
            if (added.Count > 0) { TrySave(); Changed?.Invoke(); }
            var main = screens.FirstOrDefault(s => s.Main);
            _main = main?.Key;
            return main is { Hdr: not null } && _saved.Screens!.First(x => x.Key == main.Key).Use ? main : null;
        }
    }

    private Displays.ScreenInfo? TryMain()
    {
        try { return MainOf(_pc.Screens()); }
        catch (Exception ex) { Log.Warn("HDR: which screens are on: " + ex.Message); return null; }
    }

    /// <summary>HDR on the main screen is GearTray's to switch off, whoever switched it on.</summary>
    private void OweMain()
    {
        if (TryMain() is { Hdr: true } main) Owe(main.Key);
    }

    private void Owe(string key)
    {
        lock (_gate)
        {
            if (_saved.Switched!.Contains(key)) return;
            _saved.Switched.Add(key);
            TrySave();
        }
    }

    private void SwitchOn(long now)
    {
        if (_tryUntil is not long until || now < _nextTry) return;
        try
        {
            var main = MainOf(_pc.Screens());
            _hasHdr = main is not null;
            _problem = main is null ? "the main screen has no HDR, or it isn't ticked" : null;
            if (main is { Hdr: false })
            {
                Owe(main.Key); // before it's on
                Switch(main, true);
            }
            else if (main is not null && _decider.Automatic) Owe(main.Key); // on already: still off afterwards
            _tryUntil = null;
        }
        catch (Exception ex)
        {
            // Windows refuses for a moment while screens change. But not much later either: in the middle of a game nobody wants the screen to go black.
            _problem = ex.Message;
            _nextTry = now + 500;
            if (now < until) return;
            _tryUntil = null;
            Log.Warn($"HDR couldn't be switched on for {_decider.Reason}: {ex.Message}");
        }
    }

    private bool _offFailed;

    private void SwitchOff(long now)
    {
        _tryUntil = null;
        if (now < _nextTry) return;
        try
        {
            var screens = _pc.Screens();
            _hasHdr = MainOf(screens) is not null;
            List<string> owed;
            lock (_gate) owed = [.. _saved.Switched!];
            foreach (string key in owed)
            {
                if (screens.FirstOrDefault(s => s.Key == key) is not { } screen) continue; // off or unplugged: when it's back (ScreensChanged)
                if (screen.Hdr == true) Switch(screen, false);
                lock (_gate) { _saved.Switched!.Remove(key); TrySave(); }
            }
            (_problem, _offFailed, _nextTry) = (null, false, long.MaxValue);
        }
        catch (Exception ex)
        {
            if (!_offFailed) Log.Warn($"HDR couldn't be switched off: {ex.Message}. Trying again every five seconds");
            (_problem, _offFailed, _nextTry) = (ex.Message, true, now + 5000);
        }
    }

    private void Switch(Displays.ScreenInfo screen, bool on)
    {
        var watch = Stopwatch.StartNew();
        _pc.SetHdr(screen, on);
        long took = watch.ElapsedMilliseconds;
        Switched?.Invoke();
        int hz = _pc.Screens().FirstOrDefault(s => s.Key == screen.Key)?.Hz ?? 0;
        string reason;
        lock (_gate) reason = _decider.Reason;
        Log.Info($"HDR {(on ? "on for " + reason : "off")}: {screen.Name}, {took} ms{(PcSettings.Near(hz, screen.Hz) ? "" : $", and the refresh rate went from {screen.Hz} to {hz} Hz")}");
    }

    // ---------- the file ----------

    private Saved Load()
    {
        try
        {
            if (!File.Exists(_file)) return new Saved();
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_file)) ?? throw new JsonException("it's empty");
            saved.Switched = [.. (saved.Switched ?? []).Where(k => k is { Length: > 0 })];
            saved.Games = [.. (saved.Games ?? []).Where(g => g is { Key.Length: > 0, Name: not null, Folder: not null, Exe: not null })];
            saved.Screens = [.. (saved.Screens ?? []).Where(s => s is { Key.Length: > 0, Name: not null })];
            return saved;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"{Path.GetFileName(_file)} can't be read ({ex.Message}): HDR in games is off, and the list starts again");
            if (!_readOnly) try { File.Move(_file, _file + ".broken", overwrite: true); } catch (Exception) { }
            return new Saved();
        }
    }

    private void Save()
    {
        if (_readOnly) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        SafeFile.Write(_file, JsonSerializer.Serialize(_saved, new JsonSerializerOptions { WriteIndented = true }), durable: true);
    }

    private void TrySave()
    {
        try { Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"{Path.GetFileName(_file)} couldn't be written: {ex.Message}"); }
    }
}

/// <summary>The PC itself.</summary>
internal sealed unsafe class WindowsPc : IHdrPc
{
    [DllImport("kernel32.dll")] private static extern bool K32EnumProcesses(uint* pids, uint size, out uint needed);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder name, ref int size);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }

    private uint[] _pids = new uint[4096];
    private RegistryKey? _steam;

    public long Now => Environment.TickCount64;
    public IReadOnlyList<Displays.ScreenInfo> Screens() => Displays.Screens();

    public void SetHdr(Displays.ScreenInfo screen, bool on)
    {
        Displays.SetHdr(screen, on);
        if (Displays.Find(screen.Key)?.Hdr != on) throw new InvalidOperationException($"Windows left it {(on ? "off" : "on")}");
    }

    public IReadOnlyCollection<uint> Processes()
    {
        while (true)
        {
            uint got;
            fixed (uint* p = _pids) if (!K32EnumProcesses(p, (uint)_pids.Length * 4, out got)) throw new System.ComponentModel.Win32Exception();
            int count = (int)got / 4;
            if (count < _pids.Length) return new ArraySegment<uint>(_pids, 0, count);
            _pids = new uint[_pids.Length * 2];
        }
    }

    public string? PathOf(uint pid)
    {
        IntPtr h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    public bool Runs(string exe)
    {
        var all = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
        foreach (var p in all) p.Dispose();
        return all.Length > 0;
    }

    /// <summary>Any program of the user's could write this value: all it can do is have HDR come on for a game that's ticked.</summary>
    public int SteamRunning()
    {
        try
        {
            _steam ??= Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            return _steam?.GetValue("RunningAppID") is int id ? id : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ObjectDisposedException)
        {
            _steam?.Dispose(); // Steam was removed or installed again
            _steam = null;
            return 0;
        }
    }

    public (uint Pid, string Path)? WholeScreen()
    {
        IntPtr hwnd = GetForegroundWindow();
        var info = new MONITORINFO { Size = sizeof(MONITORINFO) };
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r) || !GetMonitorInfoW(MonitorFromWindow(hwnd, 2 /* nearest */), ref info)) return null;
        if (r.Left > info.Monitor.Left || r.Top > info.Monitor.Top || r.Right < info.Monitor.Right || r.Bottom < info.Monitor.Bottom) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid != 0 && pid != Environment.ProcessId && PathOf(pid) is { } path ? (pid, path) : null;
    }

    public Task<string[]?> DisplayHolders() => Task.Run(DisplayRequests.Read);
}
