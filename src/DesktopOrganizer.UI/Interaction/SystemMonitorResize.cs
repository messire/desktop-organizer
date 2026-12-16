namespace DesktopOrganizer.UI.Interaction;

/// <summary>
/// The size of a system monitor widget's card while it is resized (ADR-051 amendment 2026-12-16): width and height change
/// independently, each in whole steps of the minimum widget distance, so equal steps line up across neighbouring widgets.
/// The top-left stays; growth stops at the last whole step that keeps the minimum distance to the neighbours and stays in
/// the work area. Pure: all values are desktop DIP card rectangles.
/// </summary>
internal static class SystemMonitorResize
{
    private const double Eps = 0.5;

    /// <summary>Resolves the card for one resize frame.</summary>
    /// <param name="origin">The card when the gesture started.</param>
    /// <param name="delta">How far the pointer has moved since then; 0 on an axis leaves that axis exactly as it was.</param>
    /// <param name="gap">The minimum distance between widgets, also the step (<see cref="Services.IAppSettings.MonitorWidgetGap"/>); below 1 the step is 1.</param>
    /// <param name="min">The smallest card.</param>
    /// <param name="obstacles">The other widgets' cards and the panels.</param>
    /// <param name="work">The work area of the monitor the widget is on.</param>
    /// <returns>The resized card.</returns>
    public static Rect Resolve(Rect origin, Vector delta, double gap, Size min, IReadOnlyList<Rect> obstacles, Rect work)
    {
        ArgumentNullException.ThrowIfNull(obstacles);
        gap = double.IsFinite(gap) ? Math.Max(0, gap) : 0;
        var step = Math.Max(1, gap);

        var right = work.Right;
        foreach (var o in obstacles)
        {
            if (o.X >= origin.Right - Eps && o.Y < origin.Bottom - Eps && o.Bottom > origin.Y + Eps)
            {
                right = Math.Min(right, o.X - gap);
            }
        }

        var width = ResizeAxis(origin.Width, delta.X, step, min.Width, right - origin.X);

        // Against the new width, so a corner drag cannot grow down into a widget it has just widened over.
        var bottom = work.Bottom;
        foreach (var o in obstacles)
        {
            if (o.Y >= origin.Bottom - Eps && o.X < origin.X + width - Eps && o.Right > origin.X + Eps)
            {
                bottom = Math.Min(bottom, o.Y - gap);
            }
        }

        var height = ResizeAxis(origin.Height, delta.Y, step, min.Height, bottom - origin.Y);
        return new Rect(origin.X, origin.Y, width, height);
    }

    private static double ResizeAxis(double length, double delta, double step, double min, double max)
    {
        if (Math.Abs(delta) < step / 2)
        {
            return length;
        }

        var target = Math.Round((length + delta) / step, MidpointRounding.AwayFromZero) * step;
        return delta > 0
            ? Math.Max(length, Math.Min(target, Math.Floor((max + 0.01) / step) * step))
            : Math.Min(length, Math.Max(target, Math.Ceiling((min - 0.01) / step) * step));
    }
}
