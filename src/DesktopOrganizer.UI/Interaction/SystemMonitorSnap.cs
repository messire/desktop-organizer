using DesktopOrganizer.UI.Models;

namespace DesktopOrganizer.UI.Interaction;

/// <summary>
/// Where a dragged system monitor widget's card goes (ADR-051 amendment 2026-12-15): the panels' drag pipeline in the
/// same order — grid magnet (<see cref="GridSnap"/> with the panels' grid step and magnet distance), then an edge magnet
/// that docks the card at exactly <c>gap</c> from a neighbour or aligns it with a neighbour's edge, then the hard wall
/// (<see cref="PanelCollision.ClampAgainstObstacles(Rect, double, double, IReadOnlyList{Rect}, double)"/>) that never lets
/// it come closer than <c>gap</c>. Alt (free move) skips both magnets, the wall stays. Pure: all values are desktop DIP
/// card rectangles (the visible card, not the window with its transparent margin).
/// </summary>
internal static class SystemMonitorSnap
{
    /// <summary>How close (DIP) a card edge has to come to a docking or alignment line before it is pulled onto it.</summary>
    public const double EdgeMagnet = 10;

    /// <summary>Resolves the card's top-left for one drag frame.</summary>
    /// <param name="current">The card before this frame.</param>
    /// <param name="raw">The card's top-left the pointer asks for.</param>
    /// <param name="obstacles">The other widgets' cards and the panels.</param>
    /// <param name="gridSize">The panels' grid step (<see cref="Services.IAppSettings.GridSize"/>); 1 or less is no grid.</param>
    /// <param name="gridSnapDistance">The panels' grid magnet distance (<see cref="Services.IAppSettings.GridSnapDistance"/>).</param>
    /// <param name="gap">The minimum distance to every obstacle (<see cref="Services.IAppSettings.MonitorWidgetGap"/>).</param>
    /// <param name="freeMove">Whether the free-move modifier (Alt) is down.</param>
    /// <returns>The card's new top-left.</returns>
    public static Point Resolve(Rect current, Point raw, IReadOnlyList<Rect> obstacles, int gridSize, int gridSnapDistance, double gap, bool freeMove)
    {
        ArgumentNullException.ThrowIfNull(obstacles);
        gap = double.IsFinite(gap) ? Math.Max(0, gap) : 0;
        var x = raw.X;
        var y = raw.Y;
        if (!freeMove)
        {
            (x, y) = GridSnap.Snap(x, y, gridSize, gridSnapDistance);
            var size = current.Size;
            x = SnapAxis(x, size.Width, y, size.Height, obstacles, gap, horizontal: true);
            y = SnapAxis(y, size.Height, x, size.Width, obstacles, gap, horizontal: false);
        }

        return PanelCollision.ClampAgainstObstacles(current, x, y, obstacles, gap).TopLeft;
    }

    // One axis: `pos`/`length` along it, `cross`/`crossLength` across it. Only neighbours whose cross range comes within
    // the gap plus the magnet can dock or align (a widget far above another does not jump sideways to line up with it).
    private static double SnapAxis(double pos, double length, double cross, double crossLength, IReadOnlyList<Rect> obstacles, double gap, bool horizontal)
    {
        var best = pos;
        var bestDistance = EdgeMagnet + 0.001;
        var reach = gap + EdgeMagnet;
        for (var i = 0; i < obstacles.Count; i++)
        {
            var o = obstacles[i];
            var oStart = horizontal ? o.X : o.Y;
            var oEnd = horizontal ? o.Right : o.Bottom;
            var oCrossStart = horizontal ? o.Y : o.X;
            var oCrossEnd = horizontal ? o.Bottom : o.Right;
            if (cross > oCrossEnd + reach || cross + crossLength < oCrossStart - reach)
            {
                continue;
            }

            Consider(oEnd + gap);              // dock after it
            Consider(oStart - gap - length);   // dock before it
            Consider(oStart);                  // align the leading edges
            Consider(oEnd - length);           // align the trailing edges
        }

        return best;

        void Consider(double candidate)
        {
            var distance = Math.Abs(candidate - pos);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }
        }
    }
}
