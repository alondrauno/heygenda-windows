using System.Diagnostics;

namespace HeyGenda.Core.Features;

/// <summary>What Windows tells the app about the machine (Todo-first desktop spec LIFE-01, test T12).</summary>
public enum SystemSignal
{
    /// <summary>The machine is going to sleep or hibernate.</summary>
    Suspending,
    /// <summary>The machine woke up.</summary>
    Resumed,
    /// <summary>No network connection is left.</summary>
    NetworkLost,
    /// <summary>A network connection is back.</summary>
    NetworkAvailable,
    /// <summary>The session was locked (no work follows).</summary>
    SessionLocked,
    /// <summary>The session was unlocked (no work follows).</summary>
    SessionUnlocked,
}

/// <summary>
/// The source of power, network and session signals. The Windows one (HeyGenda.App, WindowsSystemSignals) is the only
/// place in the app that listens to those Windows events; tests use their own source to simulate sleep, wake and network
/// loss and return.
/// </summary>
public interface ISystemSignals
{
    /// <summary>Raised on the thread the app works on (the UI thread in the app).</summary>
    event Action<SystemSignal>? Raised;

    /// <summary>Whether a network connection is up now.</summary>
    bool NetworkAvailable { get; }
}

/// <summary>
/// Work of a module that should catch up after a wake or a reconnect. <paramref name="IsOn"/> is asked each time, so a
/// module turned off later does nothing and one turned on later takes part.
/// </summary>
public sealed record ReconnectTarget(string Name, Func<bool> IsOn, Func<Task> CatchUpAsync);

/// <summary>
/// One catch-up after the machine wakes or the network returns (spec §LIFE-01: sleep/wake and network reconnect without
/// starting a module that is off or leaving duplicate work):
/// <list type="bullet">
/// <item>signals that arrive close together (a wake usually brings two resume messages, then the network) settle into
/// one catch-up after <see cref="Settle"/>;</item>
/// <item>sleep or network loss cancels a catch-up that has not started; nothing runs while the machine sleeps or has no
/// network, the network's return then brings the catch-up;</item>
/// <item>only modules that are on at that moment catch up, each once; a module that is off is never asked;</item>
/// <item>a signal while a catch-up runs leads to at most one more catch-up after it, never two at once;</item>
/// <item>lock and unlock start nothing.</item>
/// </list>
/// </summary>
public sealed class ModuleReconnect : IDisposable
{
    /// <summary>Time for a wake to finish and the network to come up before the catch-up.</summary>
    public static readonly TimeSpan DefaultSettle = TimeSpan.FromSeconds(3);

    private readonly ISystemSignals _signals;
    private readonly IReadOnlyList<ReconnectTarget> _targets;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _gate = new();
    private CancellationTokenSource? _pending;
    private bool _asleep, _running, _again, _disposed;
    private int _catchUps;

    public ModuleReconnect(ISystemSignals signals, IReadOnlyList<ReconnectTarget> targets, TimeSpan? settle = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _signals = signals;
        _targets = targets;
        Settle = settle ?? DefaultSettle;
        _delay = delay ?? Task.Delay;
        _signals.Raised += OnSignal;
    }

    public TimeSpan Settle { get; }

    /// <summary>How many catch-ups ran (each asks every module that is on once).</summary>
    public int CatchUps => Volatile.Read(ref _catchUps);

    /// <summary>A catch-up is waiting for its settle time.</summary>
    public bool Pending
    {
        get
        {
            lock (_gate)
                return _pending is not null;
        }
    }

    private void OnSignal(SystemSignal signal)
    {
        switch (signal)
        {
            case SystemSignal.Suspending:
                lock (_gate)
                {
                    _asleep = true;
                    CancelPending();
                }

                break;
            case SystemSignal.NetworkLost:
                lock (_gate)
                    CancelPending();
                break;
            case SystemSignal.Resumed:
                lock (_gate)
                    _asleep = false;
                Schedule();
                break;
            case SystemSignal.NetworkAvailable:
                bool asleep;
                lock (_gate)
                    asleep = _asleep;
                if (!asleep)
                    Schedule();
                break;
            default:
                // Lock and unlock: nothing to catch up.
                break;
        }
    }

    private void CancelPending()
    {
        _pending?.Cancel();
        _pending = null;
    }

    private void Schedule()
    {
        CancellationTokenSource cancel;
        lock (_gate)
        {
            if (_disposed || _pending is not null)
                return; // already waiting: this signal joins it
            cancel = _pending = new CancellationTokenSource();
        }

        _ = AfterSettleAsync(cancel);
    }

    private async Task AfterSettleAsync(CancellationTokenSource cancel)
    {
        try
        {
            await _delay(Settle, cancel.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (_gate)
        {
            if (_pending != cancel || cancel.IsCancellationRequested || _disposed)
                return;
            _pending = null;
            // Still no network: its return (NetworkAvailable) schedules the catch-up.
            if (!_signals.NetworkAvailable)
                return;
            if (_running)
            {
                _again = true;
                return;
            }

            _running = true;
        }

        cancel.Dispose();
        await RunAsync().ConfigureAwait(true);
    }

    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                Interlocked.Increment(ref _catchUps);
                foreach (var target in _targets)
                {
                    if (Volatile.Read(ref _disposed) || !target.IsOn())
                        continue;
                    try
                    {
                        await target.CatchUpAsync().ConfigureAwait(true);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        // One module's failure (reported by the module itself) never stops another's catch-up.
                        Debug.WriteLine($"Catch-up of {target.Name} failed: {ex.GetType().Name}");
                    }
                }

                lock (_gate)
                {
                    if (!_again || _disposed)
                    {
                        _running = false;
                        return;
                    }

                    _again = false;
                }
            }
        }
        catch
        {
            lock (_gate)
                _running = false;
            throw;
        }
    }

    public void Dispose()
    {
        _signals.Raised -= OnSignal;
        lock (_gate)
        {
            _disposed = true;
            CancelPending();
        }
    }
}
