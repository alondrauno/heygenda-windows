using System.Net.NetworkInformation;
using System.Windows.Threading;
using HeyGenda.Core.Features;
using Microsoft.Win32;

namespace HeyGenda.App.Shell;

/// <summary>
/// The app's only listener for Windows power, session and network events (Todo-first desktop spec T12). It does no
/// work itself: it passes each event to the UI thread as a <see cref="SystemSignal"/>, and <see cref="ModuleReconnect"/>
/// decides what, if anything, catches up.
/// </summary>
public sealed class WindowsSystemSignals : ISystemSignals, IDisposable
{
    private readonly Dispatcher _dispatcher;

    public WindowsSystemSignals(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
    }

    public event Action<SystemSignal>? Raised;

    public bool NetworkAvailable => NetworkInterface.GetIsNetworkAvailable();

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
            Raise(SystemSignal.Suspending);
        else if (e.Mode == PowerModes.Resume)
            Raise(SystemSignal.Resumed);
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
            Raise(SystemSignal.SessionLocked);
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
            Raise(SystemSignal.SessionUnlocked);
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) =>
        Raise(e.IsAvailable ? SystemSignal.NetworkAvailable : SystemSignal.NetworkLost);

    private void Raise(SystemSignal signal) => _dispatcher.BeginInvoke(() => Raised?.Invoke(signal));

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
    }
}
