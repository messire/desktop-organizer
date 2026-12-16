using DesktopOrganizer.UI.Models;

namespace DesktopOrganizer.UI.Services;

/// <summary>
/// What <see cref="SystemMonitorManager"/> needs from a page's monitor — its widget windows as one unit — kept as an
/// interface so the lease and lifecycle policy can be tested without WPF windows.
/// </summary>
internal interface ISystemMonitorView
{
    /// <summary>
    /// Raised (UI thread) when the user finished moving or resizing a widget window, or one had to be moved back onto a
    /// monitor: the widget key (<see langword="null"/> = the whole strip) and its new geometry.
    /// </summary>
    event Action<string?, SystemMonitorGeometry>? GeometryChanged;

    /// <summary>Applies the persisted state for the first time: blocks, WAN line, placement. Does not show the window.</summary>
    /// <param name="state">The page's monitor state.</param>
    void Initialize(SystemMonitorState state);

    /// <summary>Applies changed blocks / WAN setting to a live window; geometry is left as the user placed it.</summary>
    /// <param name="state">The page's monitor state.</param>
    void UpdateConfiguration(SystemMonitorState state);

    /// <summary>Shows the window and starts its refresh.</summary>
    void Present();

    /// <summary>Hides the window and stops its refresh (its metric lease is released by the caller).</summary>
    void Suspend();

    /// <summary>Re-asserts the desktop layer after an Explorer restart.</summary>
    /// <returns><see langword="false"/> when the native window did not survive and the view must be rebuilt.</returns>
    bool ReassertAfterShellRestart();

    /// <summary>Closes the window for good.</summary>
    void Close();
}
