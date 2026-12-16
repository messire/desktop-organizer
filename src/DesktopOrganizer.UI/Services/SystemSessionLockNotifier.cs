using System.Windows.Threading;
using Microsoft.Win32;

namespace DesktopOrganizer.UI.Services;

/// <summary>
/// <see cref="ISessionLockNotifier"/> over <see cref="SystemEvents.SessionSwitch"/>. That event is static and is
/// raised on a system thread: the notifier subscribes to it only while at least one handler is attached (a static
/// event keeps its subscriber alive for the whole process) and marshals every notification onto the UI dispatcher.
/// Lock and disconnect are tracked separately (<see cref="SessionAvailability"/>); <see cref="LockChanged"/> reports
/// "locked or disconnected" and is raised only when that combined value changes.
/// </summary>
internal sealed class SystemSessionLockNotifier : ISessionLockNotifier
{
    private readonly Dispatcher _dispatcher;
    private readonly object _gate = new();
    private readonly SessionAvailability _availability = new();
    private Action<bool>? _handlers;
    private bool _subscribed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemSessionLockNotifier"/> class.
    /// </summary>
    /// <param name="dispatcher">The UI dispatcher notifications are delivered on.</param>
    public SystemSessionLockNotifier(Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        _dispatcher = dispatcher;
    }

    /// <inheritdoc />
    public event Action<bool>? LockChanged
    {
        add
        {
            lock (_gate)
            {
                _handlers += value;
                if (!_subscribed && _handlers is not null)
                {
                    SystemEvents.SessionSwitch += OnSessionSwitch;
                    _subscribed = true;
                }
            }
        }

        remove
        {
            lock (_gate)
            {
                _handlers -= value;
                if (_subscribed && _handlers is null)
                {
                    SystemEvents.SessionSwitch -= OnSessionSwitch;
                    _subscribed = false;
                }
            }
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        bool locked;
        lock (_gate)
        {
            if (!_availability.Apply(e.Reason))
            {
                return;
            }

            locked = _availability.IsUnavailable;
        }

        UiDispatch.TryBeginInvoke(_dispatcher, () =>
        {
            Action<bool>? handlers;
            lock (_gate)
            {
                handlers = _handlers;
            }

            handlers?.Invoke(locked);
        });
    }
}
