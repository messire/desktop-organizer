using DesktopOrganizer.UI.Models;

namespace DesktopOrganizer.UI.Services;

/// <summary>
/// Owns the system monitor windows of the pages (docs/PLANS/system-monitor-plan.md §1.1): at most one per page, shown
/// only for the active page, holding its <c>ISystemMetricsService</c> lease only while visible, closed when its page
/// is deleted or the monitor is removed.
/// </summary>
public interface ISystemMonitorManager
{
    /// <summary>Raised (UI thread) after the current page's monitor was added, removed or reconfigured, and after a page switch.</summary>
    event EventHandler? Changed;

    /// <summary>Gets the active page's monitor state, or <see langword="null"/> when it has none.</summary>
    SystemMonitorState? Current { get; }

    /// <summary>Subscribes to page changes and shows the active page's monitor, if it has one. Idempotent; UI thread.</summary>
    void Start();

    /// <summary>Adds a monitor with default blocks to the active page (no-op when it already has one) and persists.</summary>
    void AddToCurrentPage();

    /// <summary>Removes the active page's monitor (no-op when it has none) and persists.</summary>
    void RemoveFromCurrentPage();

    /// <summary>Changes the active page's monitor settings (blocks, ping host, WAN) and persists; no-op without a monitor.</summary>
    /// <param name="change">Maps the current state to the new one.</param>
    void Update(Func<SystemMonitorState, SystemMonitorState> change);

    /// <summary>Re-asserts the desktop layer after an Explorer restart; rebuilds the window if it died with the shell.</summary>
    void ReassertAfterShellRestart();
}
