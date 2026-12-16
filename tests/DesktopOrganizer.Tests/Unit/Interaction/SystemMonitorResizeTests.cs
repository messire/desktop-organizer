using System.Windows;
using DesktopOrganizer.UI.Interaction;

namespace DesktopOrganizer.Tests.Unit.Interaction;

/// <summary><see cref="SystemMonitorResize.Resolve"/>: independent axes, whole steps of the gap, walls at the gap.</summary>
[Trait(UnitTests, "DesktopOrganizer.UI")]
public sealed class SystemMonitorResizeTests
{
    private static readonly Rect Work = new(0, 0, 1000, 800);
    private static readonly Rect Card = new(100, 100, 147, 90);
    private static readonly Size Min = new(82, 45);

    /// <summary>One axis changes in multiples of the step, the other keeps its exact value.</summary>
    /// <param name="dx">Pointer movement on X.</param>
    /// <param name="dy">Pointer movement on Y.</param>
    /// <param name="width">Expected width.</param>
    /// <param name="height">Expected height.</param>
    [Theory]
    [InlineData(3, 0, 147, 90)]
    [InlineData(5, 0, 152, 90)]
    [InlineData(20, 0, 168, 90)]
    [InlineData(-20, 0, 128, 90)]
    [InlineData(0, 30, 147, 120)]
    [InlineData(20, -20, 168, 72)]
    public void Axes_change_independently_in_steps(double dx, double dy, double width, double height)
        => Assert.Equal(new Rect(100, 100, width, height), SystemMonitorResize.Resolve(Card, new Vector(dx, dy), 8, Min, [], Work));

    /// <summary>The size stays between the smallest whole step and the last one inside the work area.</summary>
    [Fact]
    public void Stops_at_minimum_and_work_area()
    {
        Assert.Equal(new Size(88, 48), SystemMonitorResize.Resolve(Card, new Vector(-500, -500), 8, Min, [], Work).Size);
        Assert.Equal(new Size(896, 696), SystemMonitorResize.Resolve(Card, new Vector(5000, 5000), 8, Min, [], Work).Size);
    }

    /// <summary>Growing stops at the last whole step that keeps the gap; a neighbour on another row does not matter.</summary>
    [Fact]
    public void Keeps_the_gap_to_neighbours()
    {
        var right = new Rect(300, 100, 50, 50);
        var elsewhere = new Rect(260, 400, 50, 50);

        var card = SystemMonitorResize.Resolve(Card, new Vector(400, 0), 8, Min, [right, elsewhere], Work);

        Assert.Equal(192, card.Width);
        Assert.Equal(90, card.Height);
    }

    /// <summary>A corner drag that widens the card over a lower neighbour stops above it.</summary>
    [Fact]
    public void Corner_height_is_checked_against_the_new_width()
    {
        var below = new Rect(300, 300, 50, 50);

        var card = SystemMonitorResize.Resolve(Card, new Vector(300, 300), 8, Min, [below], Work);

        Assert.Equal(new Size(448, 192), card.Size);
    }

    /// <summary>A card already closer than the gap is neither pushed back nor allowed to grow.</summary>
    [Fact]
    public void Too_close_already_stays()
        => Assert.Equal(Card, SystemMonitorResize.Resolve(Card, new Vector(50, 0), 8, Min, [new Rect(250, 100, 50, 50)], Work));

    /// <summary>With the distance set to 0 the size follows the pointer in single units.</summary>
    [Fact]
    public void Zero_gap_uses_single_unit_steps()
        => Assert.Equal(150, SystemMonitorResize.Resolve(Card, new Vector(3, 0), 0, Min, [], Work).Width);
}
