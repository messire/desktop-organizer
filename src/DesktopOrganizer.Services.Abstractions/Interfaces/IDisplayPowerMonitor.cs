namespace DesktopOrganizer.Services.Abstractions;

/// <summary>
/// Tells when the console display is turned off (monitor power-save, "turn off the display after N minutes",
/// the display key) and when it is back, so background pollers (the system monitor) can pause while nothing can be
/// seen even though the session is still unlocked.
/// </summary>
/// <remarks>
/// Listening is subscription-driven: the first handler added creates a hidden listener window registered for
/// <c>GUID_CONSOLE_DISPLAY_STATE</c>, removing the last one unregisters the notification and destroys the window. Add
/// and remove handlers on the WPF UI thread (the listener window needs that thread's message loop); notifications are
/// raised on the same thread.
/// </remarks>
public interface IDisplayPowerMonitor : IDisposable
{
    /// <summary>
    /// Raised on the UI thread with <see langword="true"/> when the display turned off and <see langword="false"/> when
    /// it came back on (a dimmed display counts as on). Raised only on a change, outside the power broadcast itself.
    /// </summary>
    event Action<bool>? DisplayOffChanged;

    /// <summary>Gets a value indicating whether the display is currently reported off (<see langword="false"/> while not listening).</summary>
    bool IsDisplayOff { get; }
}
