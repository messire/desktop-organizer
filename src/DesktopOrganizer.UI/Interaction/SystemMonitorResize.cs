namespace DesktopOrganizer.UI.Interaction;

/// <summary>
/// The size of a system monitor widget's card while it is resized (ADR-051 amendment 2026-12-16): width and height change
/// independently, each in whole steps of the minimum widget distance. Neighbours rarely sit on those steps, so two more sizes
/// are stops between them: the one that docks the card at exactly the minimum distance (or at the work area's edge), where
/// growth ends, and the one that lines its edge up with the edge of a widget beside it. The top-left stays. Pure: all values are desktop DIP card rectangles.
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

        var reach = gap + SystemMonitorSnap.EdgeMagnet;
        var width = ResizeAxis(
            origin.Width,
            delta.X,
            step,
            min.Width,
            right - origin.X,
            obstacles.Where(o => o.Y <= origin.Bottom + reach && o.Bottom >= origin.Y - reach).Select(o => o.Right - origin.X));

        // Against the new width, so a corner drag cannot grow down into a widget it has just widened over.
        var bottom = work.Bottom;
        foreach (var o in obstacles)
        {
            if (o.Y >= origin.Bottom - Eps && o.X < origin.X + width - Eps && o.Right > origin.X + Eps)
            {
                bottom = Math.Min(bottom, o.Y - gap);
            }
        }

        var height = ResizeAxis(
            origin.Height,
            delta.Y,
            step,
            min.Height,
            bottom - origin.Y,
            obstacles.Where(o => o.X <= origin.X + width + reach && o.Right >= origin.X - reach).Select(o => o.Bottom - origin.Y));
        return new Rect(origin.X, origin.Y, width, height);
    }

    // The size nearest to the pointer among the whole steps, the limit and the neighbours' edges (`stops`).
    private static double ResizeAxis(double length, double delta, double step, double min, double max, IEnumerable<double> stops)
    {
        if (Math.Abs(delta) < step / 2)
        {
            return length;
        }

        var low = Math.Min(length, Math.Ceiling((min - 0.01) / step) * step);
        var high = Math.Max(length, max);
        var wanted = Math.Clamp(length + delta, low, high);
        var best = Math.Round(wanted / step, MidpointRounding.AwayFromZero) * step;
        if (best > high)
        {
            best = high;
        }

        foreach (var stop in stops.Append(high))
        {
            if (stop >= low && stop <= high && Math.Abs(stop - wanted) < Math.Abs(best - wanted))
            {
                best = stop;
            }
        }

        return delta > 0 ? Math.Max(length, best) : Math.Clamp(best, low, length);
    }
}
