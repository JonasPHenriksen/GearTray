using System.Collections.Concurrent;
using GearTray.Hid;
using GearTray.Util;

namespace GearTray.Devices;

/// <summary>
/// Owns all device drivers and runs every HID operation on one background thread,
/// so the UI never blocks and devices never see concurrent commands.
/// </summary>
public sealed class DeviceManager : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _worker;

    public IReadOnlyList<GearDevice> Devices { get; }

    /// <summary>Raised (on the worker thread) after a rescan changed which devices are connected.</summary>
    public event Action? DevicesChanged;

    /// <summary>The supported peripherals. The motherboard is intentionally not included.</summary>
    public static DeviceManager CreateDefault() => new(
    [
        new RogOmniMouse(),
        new RazerHuntsmanElite(),
        new ArctisNovaProWireless(),
        new WacomIntuos(),
    ]);

    public DeviceManager(IEnumerable<GearDevice> devices)
    {
        Devices = devices.ToList();
        _worker = new Thread(Run) { IsBackground = true, Name = "GearTray devices" };
        _worker.Start();
        HidConnection.Lost += OnHandleLost;
    }

    // Devices whose handle went dead while Windows still lists them (replugged faster than a rescan, or a USB reset):
    // opened again by the next rescan, at most once per 30 s each so a device in trouble isn't reopened in a loop.
    private readonly HashSet<GearDevice> _lost = [];
    private readonly Dictionary<GearDevice, long> _reopenedAt = [];
    private int _reopenQueued;

    private void OnHandleLost(HidDeviceInfo info)
    {
        var dev = Devices.FirstOrDefault(d => d.Matches(info.VendorId, info.ProductId));
        // A device that isn't open (or is being opened) isn't reopened from here: a failing Attach would otherwise
        // queue the next rescan, which attaches and fails again, in a tight loop.
        if (dev is null || !dev.Connected) return;
        lock (_lost)
        {
            _lost.Add(dev);
            // Reopened less than 30 s ago: stays marked, and the first rescan after the 30 s opens it again; a rescan
            // for every failed call (frames streamed to the keyboard) would only enumerate for nothing.
            if (_reopenedAt.TryGetValue(dev, out long at) && Environment.TickCount64 - at < 30_000) return;
        }
        // After the failing action has finished: it's still running on the worker thread right now.
        if (Interlocked.Exchange(ref _reopenQueued, 1) == 0)
            _ = RunAsync(() => { Volatile.Write(ref _reopenQueued, 0); Rescan(); });
    }

    public T? Get<T>() where T : GearDevice => Devices.OfType<T>().FirstOrDefault();

    public Task RunAsync(Action action) => RunAsync(() => { action(); return true; });

    public Task<T> RunAsync<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _queue.Add(() =>
            {
                try { tcs.SetResult(func()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
        }
        catch (InvalidOperationException) when (_queue.IsAddingCompleted)
        {
            // Closed by Dispose: a late caller (a timer tick while exiting) gets a cancelled task instead of an
            // exception, which on a thread-pool thread would end the process.
            tcs.SetCanceled();
        }
        return tcs.Task;
    }

    /// <summary>Synchronous version for the CLI.</summary>
    public T Run<T>(Func<T> func) => RunAsync(func).GetAwaiter().GetResult();

    public Task RescanAsync() => RunAsync(Rescan);

    /// <summary>Close every handle and scan again (after sleep, handles can silently go stale).</summary>
    public Task ReconnectAllAsync() => RunAsync(() =>
    {
        foreach (var d in Devices)
        {
            try { d.Detach(); } catch (Exception ex) { Log.Warn($"{d.Name}: detach: {ex.Message}"); }
        }
        Rescan();
    });

    /// <summary>Whether a connected device's handle was reported dead and may be opened again now.</summary>
    private bool TakeLost(GearDevice dev)
    {
        long now = Environment.TickCount64;
        lock (_lost)
        {
            if (!_lost.Contains(dev)) return false;
            // Too soon after the last reopen: keep the mark, so the first rescan after the 30 s takes it.
            if (_reopenedAt.TryGetValue(dev, out long at) && now - at < 30_000) return false;
            _lost.Remove(dev);
            _reopenedAt[dev] = now;
        }
        Log.Warn($"{dev.Name}: its connection stopped working while Windows still lists it; opening it again");
        return true;
    }

    /// <summary>After a successful Attach: a "lost" mark from before (or from a call that failed during it) is stale.</summary>
    private void ForgetLost(GearDevice dev)
    {
        if (dev.Connected) lock (_lost) _lost.Remove(dev);
    }

    /// <summary>
    /// A device whose connection was lost, or that is there but couldn't be opened: worth another scan. Nothing else would
    /// try it again until some USB device comes or goes (the tablet, say, whose reading ends with its connection).
    /// </summary>
    public bool NeedsRescan { get { lock (_lost) return _lost.Count > 0 || _failed.Count > 0; } }
    private readonly HashSet<GearDevice> _failed = []; // listed by Windows, but opening it failed (guarded by _lost)

    private bool _scannedOnce;

    /// <summary>Raised (on the worker thread) for each device that connected after the first scan.</summary>
    public event Action<GearDevice>? DeviceArrived;

    private void Rescan()
    {
        bool hotPlug = _scannedOnce;
        _scannedOnce = true;
        var all = HidEnumerator.Enumerate((vid, pid) => Devices.Any(d => d.Matches(vid, pid)));
        bool changed = false;
        foreach (var dev in Devices)
        {
            var mine = all.Where(i => dev.Matches(i.VendorId, i.ProductId)).ToList();
            bool wasConnected = dev.Connected;
            string? oldProblem = dev.Problem, oldDetail = dev.Detail;
            try
            {
                if (mine.Count == 0)
                {
                    if (dev.Connected) dev.Detach();
                }
                else if (!dev.Connected)
                {
                    dev.Attach(mine, hotPlug);
                    ForgetLost(dev);
                    if (dev.Connected && hotPlug) DeviceArrived?.Invoke(dev);
                }
                else
                {
                    bool reattach = dev.NeedsReattach(mine), reopen = !reattach && TakeLost(dev);
                    if (reattach || reopen)
                    {
                        dev.Detach();
                        dev.Attach(mine, hotPlug);
                        ForgetLost(dev);
                        // Opened anew, so it may have lost what was set on it (the keyboard's look): set it again.
                        if (reopen && dev.Connected) DeviceArrived?.Invoke(dev);
                    }
                }
            }
            catch (Exception ex)
            {
                // Tried again every minute: said once, not every time.
                bool known;
                lock (_lost) known = _failed.Contains(dev);
                if (!known) Log.Error($"{dev.Name}: attach failed", ex);
                try { dev.Detach(); } catch { }
            }
            lock (_lost)
            {
                if (mine.Count > 0 && !dev.Connected && dev.Problem is null) _failed.Add(dev);
                else _failed.Remove(dev);
                if (mine.Count == 0) _lost.Remove(dev); // gone altogether: Windows says so when it's back
            }
            if (dev.Connected != wasConnected || dev.Problem != oldProblem || (dev.Connected && dev.Detail != oldDetail))
            {
                changed = true;
                Log.Info($"{dev.Name}: {(dev.Connected ? "connected" : "not connected")}{(dev.Detail is null ? "" : " — " + dev.Detail)}{(dev.Problem is null ? "" : " — " + dev.Problem)}");
            }
        }
        if (changed) DevicesChanged?.Invoke();
    }

    private void Run()
    {
        foreach (var action in _queue.GetConsumingEnumerable())
        {
            try { action(); }
            catch (Exception ex) { Log.Error("Device worker", ex); }
        }
    }

    public void Dispose()
    {
        HidConnection.Lost -= OnHandleLost;
        _queue.Add(() => { foreach (var d in Devices) { try { d.Detach(); } catch { } } });
        _queue.CompleteAdding();
        _worker.Join(2000);
    }
}
