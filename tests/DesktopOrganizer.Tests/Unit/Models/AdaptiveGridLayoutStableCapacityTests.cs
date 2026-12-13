using DesktopOrganizer.UI.Models;

namespace DesktopOrganizer.Tests.Unit.Models;

/// <summary>
/// Unit tests for <see cref="AdaptiveGridLayout.StableRowCapacity"/>: the column count of a
/// <see cref="IconLayoutPolicy.LegacyStretch"/> panel must not depend on whether its "Auto" vertical
/// scrollbar happened to be visible on the previous pass (after a start the panel showed 8 icons and a
/// scrollbar, after a resize of the same size 9 icons in one row).
/// </summary>
[Trait(UnitTests, "UI")]
public class AdaptiveGridLayoutStableCapacityTests
{
    private const double Cell = 84d;
    private const double RowCell = 92d;
    private const double Gap = 4d;
    private const double M = 42d;
    private const double Mv = 46d;
    private const double ScrollBar = 12d;

    // 2*42 + 9*84 + 8*4 = 872: nine cells fit exactly into the full 872 DIP width, eight into 860.
    private const double FullWidth = 872d;

    // One row: 2*46 + 92 = 184.
    private const double OneRowHeight = 184d;

    /// <summary>
    /// Verifies that a scrollbar-narrowed width does not drop a column when the wider layout fits the
    /// viewport without a scrollbar.
    /// </summary>
    [Fact]
    public void ScrollBarVisible_ContentFitsWithoutIt_UsesTheWiderLayout()
    {
        var capacity = AdaptiveGridLayout.StableRowCapacity(9, FullWidth - ScrollBar, FullWidth, OneRowHeight, Cell, RowCell, Gap, M, Mv);

        Assert.Equal(9, capacity);
    }

    /// <summary>
    /// Verifies that the stable result equals the result of the pass without a scrollbar, so both passes agree.
    /// </summary>
    [Fact]
    public void ScrollBarVisibleAndHidden_GiveTheSameCapacity()
    {
        var withScrollBar = AdaptiveGridLayout.StableRowCapacity(9, FullWidth - ScrollBar, FullWidth, OneRowHeight, Cell, RowCell, Gap, M, Mv);
        var withoutScrollBar = AdaptiveGridLayout.StableRowCapacity(9, FullWidth, FullWidth, OneRowHeight, Cell, RowCell, Gap, M, Mv);

        Assert.Equal(withoutScrollBar, withScrollBar);
    }

    /// <summary>
    /// Verifies that the narrowed width is kept when the content needs the scrollbar even with the wider layout.
    /// </summary>
    [Fact]
    public void ContentNeedsTheScrollBarAnyway_KeepsTheNarrowerLayout()
    {
        var capacity = AdaptiveGridLayout.StableRowCapacity(20, FullWidth - ScrollBar, FullWidth, OneRowHeight, Cell, RowCell, Gap, M, Mv);

        Assert.Equal(AdaptiveGridLayout.RowCapacity(FullWidth - ScrollBar, Cell, Gap, M), capacity);
    }

    /// <summary>
    /// Verifies that the pre-fix behaviour is kept when the scroll viewer's size is not known yet.
    /// </summary>
    [Fact]
    public void UnboundStableSize_FallsBackToTheAvailableWidth()
    {
        var capacity = AdaptiveGridLayout.StableRowCapacity(9, FullWidth - ScrollBar, double.NaN, double.NaN, Cell, RowCell, Gap, M, Mv);

        Assert.Equal(8, capacity);
    }

    /// <summary>
    /// Verifies that a stable width that is not wider than the available width changes nothing.
    /// </summary>
    [Fact]
    public void StableWidthNotWider_UsesTheAvailableWidth()
    {
        var capacity = AdaptiveGridLayout.StableRowCapacity(9, FullWidth, FullWidth - ScrollBar, OneRowHeight, Cell, RowCell, Gap, M, Mv);

        Assert.Equal(9, capacity);
    }
}
