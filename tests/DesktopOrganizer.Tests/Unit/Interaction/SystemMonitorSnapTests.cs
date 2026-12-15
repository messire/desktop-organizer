using System.Windows;
using DesktopOrganizer.UI.Interaction;

namespace DesktopOrganizer.Tests.Unit.Interaction;

/// <summary>
/// <see cref="SystemMonitorSnap.Resolve"/>: a dragged monitor widget docks at exactly the configured gap from a
/// neighbour, aligns with a neighbour's edge, follows the panels' grid magnet, never comes closer than the gap, and
/// moves freely (but still not into a neighbour) with Alt.
/// </summary>
[Trait(UnitTests, "DesktopOrganizer.UI")]
public sealed class SystemMonitorSnapTests
{
    private static readonly Rect Neighbour = new(100, 100, 100, 50);

    /// <summary>Dragged next to a neighbour, the card docks at exactly the gap and lines up with its top.</summary>
    [Fact]
    public void Docks_right_of_neighbour_at_exactly_the_gap()
    {
        var current = new Rect(300, 100, 80, 50);

        var result = SystemMonitorSnap.Resolve(current, new Point(213, 104), [Neighbour], 1, 12, 8, freeMove: false);

        Assert.Equal(208, result.X);
        Assert.Equal(100, result.Y); // top edges aligned as well
    }

    /// <summary>Dragged under a neighbour, the card docks at exactly the gap and lines up with its left edge.</summary>
    [Fact]
    public void Docks_below_neighbour_at_exactly_the_gap()
    {
        var current = new Rect(100, 300, 80, 50);

        var result = SystemMonitorSnap.Resolve(current, new Point(103, 162), [Neighbour], 1, 12, 8, freeMove: false);

        Assert.Equal(158, result.Y);
        Assert.Equal(100, result.X);
    }

    /// <summary>Pushed into a neighbour, the card stops at the gap.</summary>
    [Fact]
    public void Never_closer_than_the_gap()
    {
        var current = new Rect(260, 100, 80, 50);

        // Pushed far into the neighbour: the wall stops it at the gap.
        var result = SystemMonitorSnap.Resolve(current, new Point(150, 100), [Neighbour], 1, 0, 8, freeMove: false);

        Assert.Equal(208, result.X);
    }

    /// <summary>With Alt the card is not pulled, but still cannot come closer than the gap.</summary>
    [Fact]
    public void Alt_skips_the_magnets_but_keeps_the_wall()
    {
        var current = new Rect(300, 100, 80, 50);

        var free = SystemMonitorSnap.Resolve(current, new Point(213, 104), [Neighbour], 1, 12, 8, freeMove: true);
        var pushed = SystemMonitorSnap.Resolve(current, new Point(150, 104), [Neighbour], 1, 12, 8, freeMove: true);

        Assert.Equal(new Point(213, 104), free);
        Assert.Equal(208, pushed.X);
    }

    /// <summary>Away from neighbours the panels' grid magnet applies.</summary>
    [Fact]
    public void Far_from_neighbours_follows_the_grid_magnet()
    {
        var current = new Rect(800, 800, 80, 50);

        var result = SystemMonitorSnap.Resolve(current, new Point(602, 597), [Neighbour], 24, 12, 8, freeMove: false);

        Assert.Equal(new Point(600, 600), result);
    }

    /// <summary>A neighbour far away across the axis does not pull the card sideways.</summary>
    [Fact]
    public void Neighbour_far_across_the_axis_does_not_pull()
    {
        var current = new Rect(800, 800, 80, 50);

        // x = 203 is within the magnet of "dock after" (208), but the neighbour is 400 DIP above.
        var result = SystemMonitorSnap.Resolve(current, new Point(203, 600), [Neighbour], 1, 0, 8, freeMove: false);

        Assert.Equal(new Point(203, 600), result);
    }
}
