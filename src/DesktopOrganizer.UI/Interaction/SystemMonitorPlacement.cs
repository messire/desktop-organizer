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
    /// <summary>Smallest window width, in DIP (a widget designed narrower may go down to <see cref="MinScale"/> of its design).</summary>
    public const double MinWidth = 160;

    /// <summary>Smallest window height, in DIP (a widget designed lower may go down to <see cref="MinScale"/> of its design).</summary>
    public const double MinHeight = 48;

    /// <summary>Smallest size relative to the design size, per axis.</summary>
    public const double MinScale = 0.5;

    /// <summary>How much of the window, in DIP per axis, must stay inside some monitor's work area while dragging.</summary>
    public const double MinVisible = 48;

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
        (width, height) = ClampSize(width, height, designSize, work);

        var x = placed ? geometry.X : work.Left + Margin;
        var y = placed ? geometry.Y : work.Bottom - height - Margin;
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - width));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height));
        return new Rect(x, y, width, height);
    }

    /// <summary>
    /// A reflow after the widget's design size changed (a block was switched on or off): each axis keeps its own scale, and the
    /// result is pulled into the work area. An unchanged design leaves the bounds alone.
    /// </summary>
    /// <param name="bounds">The current window bounds.</param>
    /// <param name="oldDesign">The design size the bounds belong to.</param>
    /// <param name="newDesign">The new design size.</param>
    /// <param name="work">The work area of the monitor the window is on.</param>
    /// <returns>The new bounds.</returns>
    public static Rect Reflow(Rect bounds, Size oldDesign, Size newDesign, Rect work)
    {
        if (oldDesign == newDesign || oldDesign.Width <= 0 || oldDesign.Height <= 0)
        {
            return bounds;
        }

        var (width, height) = ClampSize(
            bounds.Width * newDesign.Width / oldDesign.Width, bounds.Height * newDesign.Height / oldDesign.Height, newDesign, work);
        var x = Math.Clamp(bounds.X, work.Left, Math.Max(work.Left, work.Right - width));
        var y = Math.Clamp(bounds.Y, work.Top, Math.Max(work.Top, work.Bottom - height));
        return new Rect(x, y, width, height);
    }

    /// <summary>The window around a widget's card: the card plus its margin, which scales with the content (the smaller axis scale).</summary>
    /// <param name="card">The visible card.</param>
    /// <param name="design">The widget's design size, margin included.</param>
    /// <param name="margin">The margin in design units.</param>
    /// <returns>The window bounds.</returns>
    public static Rect WindowForCard(Rect card, Size design, double margin)
    {
        var inset = margin * Math.Min(
            card.Width / Math.Max(1, design.Width - (2 * margin)), card.Height / Math.Max(1, design.Height - (2 * margin)));
        return new Rect(card.X - inset, card.Y - inset, card.Width + (2 * inset), card.Height + (2 * inset));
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

    private static (double Width, double Height) ClampSize(double width, double height, Size design, Rect work)
    {
        var minWidth = Math.Min(MinWidth, design.Width * MinScale);
        var minHeight = Math.Min(MinHeight, design.Height * MinScale);
        return (Math.Clamp(width, minWidth, Math.Max(minWidth, work.Width)), Math.Clamp(height, minHeight, Math.Max(minHeight, work.Height)));
    }
}
