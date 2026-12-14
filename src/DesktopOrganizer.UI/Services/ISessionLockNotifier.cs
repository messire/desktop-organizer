namespace DesktopOrganizer.UI.Services;

/// <summary>
/// Tells when the interactive session stops being visible to the user (workstation locked, or the console / remote
/// session disconnected) and when it is back. Lets consumers that poll in the background (the system monitor) pause
/// while nobody can see them.
/// </summary>
internal interface ISessionLockNotifier
{
    /// <summary>
    /// Raised on the UI thread with <see langword="true"/> when the session became unavailable and
    /// <see langword="false"/> when it came back. Subscribing starts listening to the system; removing the last
    /// handler stops it, so a subscriber must unsubscribe when it is disposed.
    /// </summary>
    event Action<bool>? LockChanged;
}
