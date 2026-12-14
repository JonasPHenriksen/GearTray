using System.Diagnostics;
using GearTray.Input;

namespace GearTray.Util;

/// <summary>One second's reading: the PC's load (null when nobody needs it), network speed, and the running game.</summary>
public sealed record PcSample(DateTime Time, PcStatsInfo? Stats, double? Down, double? Up, GameSession? Game);

/// <summary>What the users of the sampler need this second: PC stats at all, and the game's frame rate.</summary>
public readonly record struct SamplerNeeds(bool Stats, bool Fps);

/// <summary>
/// The one place that reads the PC's load, once a second, for the base-station screen and the history alike (two
/// readers would each see only half of the CPU's time, and the FPS trace can only watch one game). It runs only while
/// something uses it, and reads only what is needed right now: no PC stats on the desktop unless the history wants
/// them, the FPS trace only while a game runs. Each reading takes well under a millisecond (see AverageTickMs).
/// </summary>
public sealed class PcSampler : IDisposable
{
    private readonly Func<GameSession?> _game;
    private readonly Func<bool, SamplerNeeds> _needs;
    private readonly HashSet<string> _users = [];
    private readonly object _gate = new();
    private System.Threading.Timer? _timer;
    private int _busy;
    private volatile PcSample? _latest;
    private long _ticks;

    /// <param name="game">The running game (still counts while alt-tabbed), safe from any thread.</param>
    /// <param name="needs">Given whether a game runs: what the users want read.</param>
    public PcSampler(Func<GameSession?> game, Func<bool, SamplerNeeds> needs)
    {
        _game = game;
        _needs = needs;
    }

    /// <summary>The newest reading (up to a second old), or null before the first one.</summary>
    public PcSample? Latest => _latest;

    /// <summary>Raised on the sampler's thread after every reading. Keep handlers short.</summary>
    public event Action<PcSample>? Sampled;

    /// <summary>Recent average time one reading took, in milliseconds (for the Insights tab's cost line).</summary>
    public double AverageTickMs => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _avgBits));
    private long _avgBits;

    public bool Running { get { lock (_gate) return _timer is not null; } }

    /// <summary>Start (on = true) or stop needing readings, by name ("screen", "history").</summary>
    public void Use(string who, bool on)
    {
        lock (_gate)
        {
            if (on) _users.Add(who); else _users.Remove(who);
            if (_users.Count > 0 && _timer is null)
            {
                // PcStats takes its first CPU times when first used: now, so the first reading spans the 250 ms to it.
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(PcStats).TypeHandle);
                _timer = new System.Threading.Timer(_ => Tick(), null, 250, 1000);
            }
            else if (_users.Count == 0 && _timer is not null)
            {
                _timer.Dispose();
                _timer = null;
                _latest = null;
                FpsCounter.Stop();
            }
        }
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return; // the previous reading is still going
        try
        {
            long start = Stopwatch.GetTimestamp();
            var game = _game();
            var needs = _needs(game is not null);
            bool fps = needs.Fps && game is not null;
            // Under _gate and only while running: a tick still going when the timer was disposed must not start a trace
            // after FpsCounter.Stop() (an ETW session outlives the process). FpsCounter never calls back in here.
            lock (_gate)
                if (_timer is not null) FpsCounter.Watch(fps ? game!.Pid : 0);
            PcStatsInfo? stats = null;
            if (needs.Stats || fps)
            {
                stats = PcStats.Read();
                if (fps)
                {
                    var (f, low, avg) = FpsCounter.Read();
                    stats = stats with { Fps = f, FpsLow = low, FpsAvg = avg };
                }
            }
            var (down, up) = NetworkSpeed.Read();
            var sample = new PcSample(DateTime.Now, stats, down, up, game);
            _latest = sample;
            // A moving average over roughly the last minute, skipping the first readings (they set things up).
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds, mean = AverageTickMs;
            if (++_ticks > 3) Interlocked.Exchange(ref _avgBits, BitConverter.DoubleToInt64Bits(mean == 0 ? ms : mean * 0.97 + ms * 0.03));
            if (_ticks % 30 == 0) MeasureProcess();
            Sampled?.Invoke(sample);
        }
        catch (Exception ex) { Log.Warn("PC sampler: " + ex.Message); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private TimeSpan _cpuAt;
    private long _cpuStamp;

    /// <summary>GearTray's own CPU use over the last half minute, in % of the whole CPU (as Task Manager shows it).</summary>
    public double? ProcessCpuPercent { get; private set; }

    private void MeasureProcess()
    {
        using var me = Process.GetCurrentProcess();
        var cpu = me.TotalProcessorTime;
        long now = Stopwatch.GetTimestamp();
        if (_cpuStamp != 0)
            ProcessCpuPercent = 100 * (cpu - _cpuAt).TotalSeconds / ((now - _cpuStamp) / (double)Stopwatch.Frequency) / Environment.ProcessorCount;
        (_cpuAt, _cpuStamp) = (cpu, now);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _users.Clear();
            _timer?.Dispose();
            _timer = null;
            FpsCounter.Stop(); // under _gate, so no tick can start the trace again (see Tick)
        }
    }
}
