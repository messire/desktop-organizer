using System.Globalization;
using System.Windows.Media;
using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>Per-core load bars in two columns (01–08 left, 09–16 right on a 16-core machine).</summary>
internal sealed class CpuBlock(SystemMonitorSlot slot) : SystemMonitorBlock(slot)
{
    private readonly int[] _percent = new int[SystemMetricsSnapshot.MaxCores];
    private bool _has;
    private int _count;

    /// <inheritdoc />
    protected override bool Observe(SystemMetricsSnapshot snapshot, DateTime now, bool snapshotChanged, SystemMonitorDrawContext context)
    {
        var changed = _has != snapshot.HasCpu || _count != snapshot.CoreCount;
        _has = snapshot.HasCpu;
        _count = snapshot.HasCpu ? snapshot.CoreCount : 0;
        var usage = snapshot.CoreUsage;
        for (var i = 0; i < _count; i++)
        {
            var value = (int)Math.Round(Math.Clamp(usage[i], 0, 1) * 100);
            if (_percent[i] != value)
            {
                _percent[i] = value;
                changed = true;
            }
        }

        return changed;
    }

    /// <inheritdoc />
    protected override void Draw(DrawingContext dc, SystemMonitorDrawContext context)
    {
        DrawChrome(dc, context);
        if (!_has || _count == 0)
        {
            DrawNotAvailable(dc, context);
            return;
        }

        var bounds = Slot.Bounds;
        var rows = (_count + 1) / 2;
        var rowHeight = Math.Min(18 * Slot.RowStretch, (bounds.Height - 12) / rows);
        var columnWidth = (bounds.Width - 24) / 2;
        var showLabels = rowHeight >= 11;
        var barHeight = Math.Clamp(rowHeight - 4, 2, 10 * Slot.RowStretch);
        var labelWidth = showLabels ? 24.0 : 0.0;
        var fontSize = Math.Min(11, rowHeight - 3);

        for (var i = 0; i < _count; i++)
        {
            var column = i / rows;
            var row = i % rows;
            var x = bounds.X + 8 + (column * (columnWidth + 8));
            var y = bounds.Y + 6 + (row * rowHeight);
            var barTop = y + ((rowHeight - barHeight) / 2) - 1;
            if (showLabels)
            {
                dc.DrawText(context.Label((i + 1).ToString("00", CultureInfo.InvariantCulture), fontSize, context.Palette.Secondary), new Point(x, y + Math.Max(0, (rowHeight - 18) / 2)));
            }

            context.DrawBar(dc, new Rect(x + labelWidth, barTop, columnWidth - labelWidth, barHeight), _percent[i] / 100.0);
        }
    }
}
