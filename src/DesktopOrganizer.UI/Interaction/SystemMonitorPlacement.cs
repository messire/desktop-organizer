using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.UI.Models;

namespace DesktopOrganizer.UI.Interaction;

/// <summary>
/// Resolves where the system monitor window goes from its persisted geometry: the stored monitor (or the one under the
/// stored position, or the primary), the stored size clamped into that monitor's work area, and — when nothing was ever
/// stored — a default slot at the bottom-left of the primary work area. All values are in desktop DIP, the space
/// every persisted geometry lives in (ADR-037).
/// </summary>
internal static class SystemMonitorPlacement
{
    /// <summary>Smallest window width, in DIP.</summary>
    public const double MinWidth = 160;

    /// <summary>Smallest window height, in DIP.</summary>
    public const double MinHeight = 48;

    private const double Margin = 16;

    /// <summary>Resolves the window rectangle.</summary>
    /// <param name="geometry">The persisted geometry (a non-positive size means "never placed").</param>
    /// <param name="designSize">Natural size of the strip, used for a first placement.</param>
    /// <param name="monitors">Monitor topology.</param>
    /// <returns>The rectangle, fully inside one monitor's work area.</returns>
    public static Rect Resolve(SystemMonitorGeometry geometry, Size designSize, IMonitorService monitors)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(monitors);

        var stored = new Point(geometry.X, geometry.Y);
        var monitor = (string.IsNullOrEmpty(geometry.MonitorDeviceId) ? null : monitors.FindByDeviceName(geometry.MonitorDeviceId))
            ?? monitors.FindMonitorAt(stored)
            ?? monitors.GetPrimaryMonitor();
        var work = monitor.WorkArea;

        var placed = geometry.Width > 0 && geometry.Height > 0;
        if (!placed)
        {
            monitor = monitors.GetPrimaryMonitor();
            work = monitor.WorkArea;
        }

        var width = placed ? geometry.Width : Math.Min(designSize.Width, work.Width - (2 * Margin));
        var height = placed ? geometry.Height : width * designSize.Height / Math.Max(1, designSize.Width);
        width = Math.Clamp(width, MinWidth, Math.Max(MinWidth, work.Width));
        height = Math.Clamp(height, MinHeight, Math.Max(MinHeight, work.Height));

        var x = placed ? geometry.X : work.Left + Margin;
        var y = placed ? geometry.Y : work.Bottom - height - Margin;
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - width));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height));
        return new Rect(x, y, width, height);
    }
}
