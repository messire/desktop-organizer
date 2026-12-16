using System.Windows.Media;
using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>
/// One block of the monitor: owns its <see cref="DrawingVisual"/> and decides, from the latest metrics, whether what
/// it would draw differs from what it drew last. A block redraws only when <see cref="Observe"/> reports a change
/// (or it was <see cref="Invalidate"/>d by a theme/culture/DPI change) — the surface never repaints a block whose
/// data did not move.
/// </summary>
internal abstract class SystemMonitorBlock
{
    private bool _dirty = true;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMonitorBlock"/> class.
    /// </summary>
    /// <param name="slot">Where the block draws.</param>
    protected SystemMonitorBlock(SystemMonitorSlot slot) => Slot = slot;

    /// <summary>Gets the block's placement.</summary>
    public SystemMonitorSlot Slot { get; private set; }

    /// <summary>Gets the canonical block name.</summary>
    public string Name => Slot.Name;

    /// <summary>Gets the visual the block draws into.</summary>
    public DrawingVisual Visual { get; } = new();

    /// <summary>Gets how many times the block has been drawn.</summary>
    public int RedrawCount { get; private set; }

    /// <summary>Forces the next <see cref="Update"/> to redraw (theme, culture or DPI changed).</summary>
    public void Invalidate() => _dirty = true;

    /// <summary>Observes the latest values and redraws when they changed.</summary>
    /// <param name="snapshot">The latest metrics.</param>
    /// <param name="now">The current local time.</param>
    /// <param name="snapshotChanged">Whether <paramref name="snapshot"/> holds values newer than the previous call.</param>
    /// <param name="context">Drawing resources.</param>
    /// <returns><see langword="true"/> if the block was redrawn.</returns>
    public bool Update(SystemMetricsSnapshot snapshot, DateTime now, bool snapshotChanged, SystemMonitorDrawContext context)
    {
        var changed = Observe(snapshot, now, snapshotChanged, context);
        if (!changed && !_dirty)
        {
            return false;
        }

        Redraw(context);
        return true;
    }

    /// <summary>Gives the block another place and size; it redraws with the next <see cref="Update"/> or <see cref="Redraw"/>.</summary>
    /// <param name="slot">The block's new slot.</param>
    public void MoveTo(SystemMonitorSlot slot)
    {
        Slot = slot;
        _dirty = true;
    }

    /// <summary>Draws the block's last observed data.</summary>
    /// <param name="context">Colors, labels and text helpers.</param>
    public void Redraw(SystemMonitorDrawContext context)
    {
        using (var dc = Visual.RenderOpen())
        {
            Draw(dc, context);
        }

        _dirty = false;
        RedrawCount++;
    }

    /// <summary>Takes over the values the block displays and reports whether they differ from the last drawn ones.</summary>
    /// <param name="snapshot">The latest metrics.</param>
    /// <param name="now">The current local time.</param>
    /// <param name="snapshotChanged">Whether the snapshot is newer than at the previous call.</param>
    /// <param name="context">Drawing resources (culture for formatting).</param>
    /// <returns><see langword="true"/> if the drawing would differ.</returns>
    protected abstract bool Observe(SystemMetricsSnapshot snapshot, DateTime now, bool snapshotChanged, SystemMonitorDrawContext context);

    /// <summary>Draws the block from the values taken over by <see cref="Observe"/>, in design units.</summary>
    /// <param name="dc">The drawing context.</param>
    /// <param name="context">Drawing resources.</param>
    protected abstract void Draw(DrawingContext dc, SystemMonitorDrawContext context);

    /// <summary>Draws the card background of <see cref="Slot"/>, when this block owns it.</summary>
    /// <param name="dc">The drawing context.</param>
    /// <param name="context">Drawing resources.</param>
    protected void DrawChrome(DrawingContext dc, SystemMonitorDrawContext context)
    {
        if (Slot.DrawsChrome && context.DrawsCards)
        {
            dc.DrawRoundedRectangle(context.Palette.Card, context.Palette.CardPen, Slot.Bounds, 6, 6);
        }
    }

    /// <summary>Draws a centered "not available" text in the card.</summary>
    /// <param name="dc">The drawing context.</param>
    /// <param name="context">Drawing resources.</param>
    protected void DrawNotAvailable(DrawingContext dc, SystemMonitorDrawContext context)
    {
        var text = context.Label(context.Labels.NotAvailable, 12, context.Palette.Secondary);
        var bounds = Slot.Bounds;
        dc.DrawText(text, new Point(bounds.X + ((bounds.Width - text.Width) / 2), bounds.Y + ((bounds.Height - text.Height) / 2)));
    }
}
