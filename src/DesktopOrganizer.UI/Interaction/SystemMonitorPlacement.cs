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

    /// <summary>Smallest uniform scale of the strip relative to its design size.</summary>
    public const double MinScale = 0.5;

    /// <summary>How much of the window, in DIP per axis, must stay inside some monitor's work area while dragging.</summary>
    public const double MinVisible = 48;

    private const double Margin = 16;
    private const double SnapTolerance = 0.03;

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

    /// <summary>The largest uniform scale at which a strip of <paramref name="design"/> size fits <paramref name="work"/> (never below <see cref="MinScale"/>).</summary>
    /// <param name="design">Natural size of the strip.</param>
    /// <param name="work">The monitor work area.</param>
    /// <returns>The maximum scale.</returns>
    public static double MaxScale(Size design, Rect work)
        => Math.Max(MinScale, Math.Min(work.Width / Math.Max(1, design.Width), work.Height / Math.Max(1, design.Height)));

    /// <summary>The rectangle of <paramref name="design"/> at <paramref name="scale"/> (clamped to the allowed range), top-left kept and pulled into <paramref name="work"/>.</summary>
    /// <param name="topLeft">Where the window starts.</param>
    /// <param name="design">Natural size of the strip.</param>
    /// <param name="scale">The wanted uniform scale.</param>
    /// <param name="work">The monitor work area.</param>
    /// <returns>The rectangle, fully inside <paramref name="work"/>.</returns>
    public static Rect Scaled(Point topLeft, Size design, double scale, Rect work)
    {
        var clamped = Math.Clamp(scale, MinScale, MaxScale(design, work));
        var width = Math.Min(Math.Max(MinWidth, design.Width * clamped), Math.Max(MinWidth, work.Width));
        var height = Math.Min(Math.Max(MinHeight, design.Height * clamped), Math.Max(MinHeight, work.Height));
        var x = Math.Clamp(topLeft.X, work.Left, Math.Max(work.Left, work.Right - width));
        var y = Math.Clamp(topLeft.Y, work.Top, Math.Max(work.Top, work.Bottom - height));
        return new Rect(x, y, width, height);
    }

    /// <summary>
    /// A resize gesture: the aspect ratio of <paramref name="design"/> is locked, the height follows the requested width,
    /// the scale stays between <see cref="MinScale"/> and the monitor limit, and a scale within 3 % of 1 snaps to the design size.
    /// </summary>
    /// <param name="start">Bounds at the start of the step (top-left stays).</param>
    /// <param name="design">Natural size of the strip.</param>
    /// <param name="requestedWidth">Width the pointer asks for.</param>
    /// <param name="work">The work area of the monitor the window is on.</param>
    /// <returns>The new bounds.</returns>
    public static Rect ResizeByWidth(Rect start, Size design, double requestedWidth, Rect work)
    {
        var scale = requestedWidth / Math.Max(1, design.Width);
        if (Math.Abs(scale - 1) <= SnapTolerance)
        {
            scale = 1;
        }

        return Scaled(start.TopLeft, design, scale, work);
    }

    /// <summary>The work area of the monitor under the rectangle's centre (the primary one when none contains it).</summary>
    /// <param name="bounds">The window bounds.</param>
    /// <param name="monitors">Monitor topology.</param>
    /// <returns>The work area.</returns>
    public static Rect WorkAreaFor(Rect bounds, IMonitorService monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        var center = new Point(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
        return (monitors.FindMonitorAt(center) ?? monitors.GetPrimaryMonitor()).WorkArea;
    }

    /// <summary>
    /// Keeps a dragged window reachable: at least <see cref="MinVisible"/> DIP on each axis (or the whole window when it is
    /// smaller) must stay inside one monitor's work area; a position that fails is pulled to the nearest acceptable one.
    /// </summary>
    /// <param name="proposed">Where the drag wants the window.</param>
    /// <param name="monitors">Monitor topology.</param>
    /// <returns>The position to use.</returns>
    public static Rect ClampMove(Rect proposed, IMonitorService monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        var needW = Math.Min(MinVisible, proposed.Width);
        var needH = Math.Min(MinVisible, proposed.Height);
        var areas = monitors.GetMonitors().Select(m => m.WorkArea).ToList();
        if (areas.Count == 0)
        {
            areas.Add(monitors.GetPrimaryMonitor().WorkArea);
        }

        foreach (var area in areas)
        {
            var overlap = Rect.Intersect(proposed, area);
            if (!overlap.IsEmpty && overlap.Width >= needW && overlap.Height >= needH)
            {
                return proposed;
            }
        }

        var work = WorkAreaFor(proposed, monitors);
        var minX = work.Left + needW - proposed.Width;
        var minY = work.Top + needH - proposed.Height;
        var x = Math.Clamp(proposed.X, minX, Math.Max(minX, work.Right - needW));
        var y = Math.Clamp(proposed.Y, minY, Math.Max(minY, work.Bottom - needH));
        return new Rect(x, y, proposed.Width, proposed.Height);
    }
}
