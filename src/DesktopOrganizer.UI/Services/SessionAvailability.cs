using Microsoft.Win32;

namespace DesktopOrganizer.UI.Services;

/// <summary>
/// The pure state behind <see cref="SystemSessionLockNotifier"/>: "locked" and "disconnected" are tracked separately,
/// because they end separately — a <see cref="SessionSwitchReason.ConsoleConnect"/> that follows a lock (the user
/// switched back to the console without unlocking yet) must not report the session as available again. The session is
/// unavailable while either holds. Not thread-safe; the notifier serializes access.
/// </summary>
internal sealed class SessionAvailability
{
    private bool _locked;
    private bool _disconnected;

    /// <summary>Gets a value indicating whether the session is locked or its console / remote session is disconnected.</summary>
    public bool IsUnavailable => _locked || _disconnected;

    /// <summary>Applies one session-switch notification.</summary>
    /// <param name="reason">The reason Windows reported.</param>
    /// <returns><see langword="true"/> when <see cref="IsUnavailable"/> changed.</returns>
    public bool Apply(SessionSwitchReason reason)
    {
        var before = IsUnavailable;
        switch (reason)
        {
            case SessionSwitchReason.SessionLock:
                _locked = true;
                break;
            case SessionSwitchReason.SessionUnlock:
                _locked = false;
                break;
            case SessionSwitchReason.ConsoleDisconnect:
            case SessionSwitchReason.RemoteDisconnect:
                _disconnected = true;
                break;
            case SessionSwitchReason.ConsoleConnect:
            case SessionSwitchReason.RemoteConnect:
                _disconnected = false;
                break;
            default:
                return false;
        }

        return IsUnavailable != before;
    }
}
