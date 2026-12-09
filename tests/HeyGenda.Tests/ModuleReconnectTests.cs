using HeyGenda.Core.Features;

namespace HeyGenda.Tests;

/// <summary>
/// Todo-first desktop spec T12 (sleep/wake and network reconnect), with a simulated source of Windows power, session and
/// network signals and a simulated clock: a module that is off is never asked to work, and a module that is on catches
/// up exactly once per wake or reconnect, never twice at once.
/// </summary>
public sealed class ModuleReconnectTests
{
    private sealed class FakeSignals : ISystemSignals
    {
        public event Action<SystemSignal>? Raised;

        public bool NetworkAvailable { get; set; } = true;

        public int Listeners => Raised?.GetInvocationList().Length ?? 0;

        public void Send(params SystemSignal[] signals)
        {
            foreach (var signal in signals)
            {
                if (signal == SystemSignal.NetworkLost)
                    NetworkAvailable = false;
                else if (signal == SystemSignal.NetworkAvailable)
                    NetworkAvailable = true;
                Raised?.Invoke(signal);
            }
        }
    }

    /// <summary>The settle time passes only when the test says so.</summary>
    private sealed class FakeClock
    {
        private readonly List<TaskCompletionSource> _waiting = [];

        public int Waiting => _waiting.Count(wait => !wait.Task.IsCompleted);

        public Task Delay(TimeSpan time, CancellationToken cancel)
        {
            var wait = new TaskCompletionSource();
            cancel.Register(() => wait.TrySetCanceled(cancel));
            _waiting.Add(wait);
            return wait.Task;
        }

        public void Elapse()
        {
            foreach (var wait in _waiting.ToList())
                wait.TrySetResult();
            _waiting.Clear();
        }
    }

    /// <summary>A module's catch-up work: counts calls and the most that ran at once; can be held open.</summary>
    private sealed class Module(string name, bool on = true)
    {
        private int _running;
        public bool On { get; set; } = on;
        public int Calls { get; private set; }
        public int MostAtOnce { get; private set; }
        public TaskCompletionSource? Hold { get; set; }
        public Exception? Fails { get; set; }

        public ReconnectTarget Target => new(name, () => On, RunAsync);

        private async Task RunAsync()
        {
            Calls++;
            MostAtOnce = Math.Max(MostAtOnce, ++_running);
            try
            {
                if (Fails is { } failure)
                    throw failure;
                if (Hold is { } hold)
                    await hold.Task;
            }
            finally
            {
                _running--;
            }
        }
    }

    private static (FakeSignals Signals, FakeClock Clock, ModuleReconnect Reconnect) Start(params Module[] modules)
    {
        // No test-runner context: the catch-up continues on the thread that lets the time pass, so each step is
        // deterministic (the app's UI thread plays this role).
        SynchronizationContext.SetSynchronizationContext(null);
        var signals = new FakeSignals();
        var clock = new FakeClock();
        return (signals, clock, new ModuleReconnect(signals, modules.Select(m => m.Target).ToList(), TimeSpan.FromSeconds(3), clock.Delay));
    }

    [Fact]
    public void T12_a_wake_brings_one_catch_up_of_each_module_that_is_on_after_the_settle_time()
    {
        var mail = new Module("Mail");
        var cloud = new Module("Cloud Sync");
        var (signals, clock, reconnect) = Start(mail, cloud);

        // Windows sends two resume messages on a wake, then the network comes back, then the user unlocks.
        signals.Send(SystemSignal.Suspending, SystemSignal.SessionLocked, SystemSignal.NetworkLost,
            SystemSignal.Resumed, SystemSignal.Resumed, SystemSignal.NetworkAvailable, SystemSignal.SessionUnlocked);
        Assert.Equal(0, mail.Calls); // nothing before the settle time
        Assert.Equal(1, clock.Waiting);

        clock.Elapse();

        Assert.Equal(1, mail.Calls);
        Assert.Equal(1, cloud.Calls);
        Assert.Equal(1, reconnect.CatchUps);
        Assert.False(reconnect.Pending);
    }

    [Fact]
    public void T12_a_module_that_is_off_stays_off_across_sleep_wake_and_reconnect()
    {
        var mail = new Module("Mail", on: false);
        var cloud = new Module("Cloud Sync", on: false);
        var (signals, clock, reconnect) = Start(mail, cloud);

        for (var cycle = 0; cycle < 3; cycle++)
        {
            signals.Send(SystemSignal.Suspending, SystemSignal.Resumed);
            clock.Elapse();
            signals.Send(SystemSignal.NetworkLost, SystemSignal.NetworkAvailable);
            clock.Elapse();
        }

        Assert.Equal(0, mail.Calls);
        Assert.Equal(0, cloud.Calls);
        Assert.False(mail.On);
        Assert.False(cloud.On);
        Assert.Equal(6, reconnect.CatchUps); // the catch-ups happened; nothing of a module that is off ran
    }

    [Fact]
    public void T12_with_Mail_off_and_Cloud_Sync_on_only_Cloud_Sync_catches_up()
    {
        var mail = new Module("Mail", on: false);
        var cloud = new Module("Cloud Sync");
        var (signals, clock, _) = Start(mail, cloud);

        signals.Send(SystemSignal.NetworkLost, SystemSignal.NetworkAvailable);
        clock.Elapse();

        Assert.Equal(0, mail.Calls);
        Assert.Equal(1, cloud.Calls);
    }

    [Fact]
    public void T12_the_network_returning_brings_one_catch_up_even_when_it_flaps()
    {
        var mail = new Module("Mail");
        var (signals, clock, reconnect) = Start(mail);

        signals.Send(SystemSignal.NetworkLost);
        Assert.Equal(0, clock.Waiting); // loss alone starts nothing
        signals.Send(SystemSignal.NetworkAvailable, SystemSignal.NetworkLost, SystemSignal.NetworkAvailable, SystemSignal.NetworkLost, SystemSignal.NetworkAvailable);
        clock.Elapse();

        Assert.Equal(1, mail.Calls);
        Assert.Equal(1, reconnect.CatchUps);
    }

    [Fact]
    public void T12_sleep_cancels_a_catch_up_that_has_not_started_and_nothing_runs_while_asleep()
    {
        var mail = new Module("Mail");
        var (signals, clock, reconnect) = Start(mail);

        signals.Send(SystemSignal.NetworkAvailable, SystemSignal.Suspending);
        // While asleep a network change (Windows may report one as the adapters power down or up) starts nothing.
        signals.Send(SystemSignal.NetworkLost, SystemSignal.NetworkAvailable);
        clock.Elapse();

        Assert.Equal(0, mail.Calls);
        Assert.Equal(0, reconnect.CatchUps);

        signals.Send(SystemSignal.Resumed);
        clock.Elapse();
        Assert.Equal(1, mail.Calls);
    }

    [Fact]
    public void T12_a_wake_without_network_waits_for_the_network_and_then_catches_up_once()
    {
        var mail = new Module("Mail");
        var (signals, clock, reconnect) = Start(mail);

        signals.Send(SystemSignal.Suspending, SystemSignal.NetworkLost, SystemSignal.Resumed);
        clock.Elapse();
        Assert.Equal(0, mail.Calls); // no network: no attempt that can only fail

        signals.Send(SystemSignal.NetworkAvailable);
        clock.Elapse();
        Assert.Equal(1, mail.Calls);
        Assert.Equal(1, reconnect.CatchUps);
    }

    [Fact]
    public void T12_network_loss_cancels_a_catch_up_that_has_not_started()
    {
        var mail = new Module("Mail");
        var (signals, clock, _) = Start(mail);

        signals.Send(SystemSignal.Resumed, SystemSignal.NetworkLost);
        clock.Elapse();

        Assert.Equal(0, mail.Calls);
    }

    [Fact]
    public void T12_signals_while_a_catch_up_runs_never_start_a_second_one_at_once_and_lead_to_at_most_one_more()
    {
        var mail = new Module("Mail") { Hold = new TaskCompletionSource() };
        var (signals, clock, reconnect) = Start(mail);

        signals.Send(SystemSignal.Resumed);
        clock.Elapse();
        Assert.Equal(1, mail.Calls); // running, held open (a slow server)

        // The network drops and returns three times while the sync runs.
        for (var i = 0; i < 3; i++)
        {
            signals.Send(SystemSignal.NetworkLost, SystemSignal.NetworkAvailable);
            clock.Elapse();
        }

        Assert.Equal(1, mail.Calls);
        Assert.Equal(1, mail.MostAtOnce);

        var first = mail.Hold!;
        mail.Hold = null;
        first.SetResult();

        // One more, for the network that came back during the first; never more than one at a time.
        Assert.Equal(2, mail.Calls);
        Assert.Equal(1, mail.MostAtOnce);
        Assert.Equal(2, reconnect.CatchUps);
    }

    [Fact]
    public void T12_a_module_turned_off_before_the_catch_up_is_not_asked_and_one_turned_on_later_takes_part()
    {
        var mail = new Module("Mail");
        var (signals, clock, _) = Start(mail);

        signals.Send(SystemSignal.Resumed);
        mail.On = false; // turned off in Settings → Features during the settle time
        clock.Elapse();
        Assert.Equal(0, mail.Calls);

        mail.On = true;
        signals.Send(SystemSignal.NetworkLost, SystemSignal.NetworkAvailable);
        clock.Elapse();
        Assert.Equal(1, mail.Calls);
    }

    [Fact]
    public void T12_lock_and_unlock_start_nothing()
    {
        var mail = new Module("Mail");
        var (signals, clock, reconnect) = Start(mail);

        signals.Send(SystemSignal.SessionLocked, SystemSignal.SessionUnlocked);

        Assert.Equal(0, clock.Waiting);
        clock.Elapse();
        Assert.Equal(0, mail.Calls);
        Assert.Equal(0, reconnect.CatchUps);
    }

    [Fact]
    public void T12_a_module_that_fails_to_catch_up_does_not_stop_the_others()
    {
        var mail = new Module("Mail") { Fails = new IOException("The server did not answer.") };
        var cloud = new Module("Cloud Sync");
        var (signals, clock, _) = Start(mail, cloud);

        signals.Send(SystemSignal.Resumed);
        clock.Elapse();

        Assert.Equal(1, mail.Calls);
        Assert.Equal(1, cloud.Calls);

        // And the next wake catches up again (the failure left nothing stuck).
        mail.Fails = null;
        signals.Send(SystemSignal.Suspending, SystemSignal.Resumed);
        clock.Elapse();
        Assert.Equal(2, mail.Calls);
    }

    [Fact]
    public void T12_after_closing_nothing_listens_and_a_waiting_catch_up_is_dropped()
    {
        var mail = new Module("Mail");
        var (signals, clock, reconnect) = Start(mail);
        Assert.Equal(1, signals.Listeners);

        signals.Send(SystemSignal.Resumed);
        reconnect.Dispose();
        clock.Elapse();
        signals.Send(SystemSignal.Resumed);
        clock.Elapse();

        Assert.Equal(0, signals.Listeners);
        Assert.Equal(0, mail.Calls);
    }

    [Fact]
    public async Task T12_with_the_real_clock_a_burst_of_wake_signals_settles_into_one_catch_up()
    {
        var mail = new Module("Mail");
        var signals = new FakeSignals();
        using var reconnect = new ModuleReconnect(signals, [mail.Target], TimeSpan.FromMilliseconds(150));

        signals.Send(SystemSignal.Suspending, SystemSignal.Resumed, SystemSignal.Resumed, SystemSignal.NetworkAvailable);
        await Task.Delay(50);
        signals.Send(SystemSignal.NetworkAvailable);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (reconnect.CatchUps == 0 && DateTime.UtcNow < until)
            await Task.Delay(20);
        await Task.Delay(300);

        Assert.Equal(1, mail.Calls);
        Assert.Equal(1, reconnect.CatchUps);
    }
}
