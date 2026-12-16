using System.Windows.Media;
using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>Fixed drives: letter, used percentage, free space and a usage bar each (changes at most every 30 s).</summary>
internal sealed class DisksBlock(SystemMonitorSlot slot) : SystemMonitorBlock(slot)
{
    private readonly SystemMetricsDiskInfo[] _disks = new SystemMetricsDiskInfo[SystemMetricsSnapshot.MaxDisks];
    private bool _has;
    private int _count;

    /// <inheritdoc />
    protected override bool Observe(SystemMetricsSnapshot snapshot, DateTime now, bool snapshotChanged, SystemMonitorDrawContext context)
    {
        var changed = _has != snapshot.HasDisks || _count != snapshot.DiskCount;
        _has = snapshot.HasDisks;
        _count = snapshot.HasDisks ? snapshot.DiskCount : 0;
        for (var i = 0; i < _count; i++)
        {
            var disk = snapshot.GetDisk(i);
            if (_disks[i] != disk)
            {
                _disks[i] = disk;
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
        var rowHeight = Math.Min(30 * Slot.RowStretch, (bounds.Height - 12) / _count);
        for (var i = 0; i < _count; i++)
        {
            DrawRow(dc, context, _disks[i], bounds.X + 8, bounds.Y + 6 + (i * rowHeight), bounds.Width - 16, rowHeight);
        }
    }

    private static void DrawRow(DrawingContext dc, SystemMonitorDrawContext context, SystemMetricsDiskInfo disk, double x, double y, double width, double rowHeight)
    {
        var palette = context.Palette;
        var letter = context.Text(disk.Letter + ":/", 12, palette.Primary, bold: true);
        dc.DrawText(letter, new Point(x, y));

        var barTop = y + Math.Min(rowHeight - 6, 17);
        if (!disk.IsAvailable || disk.TotalBytes == 0)
        {
            var na = context.Label(context.Labels.NotAvailable, 12, palette.Secondary);
            dc.DrawText(na, new Point(x + width - na.Width, y));
            context.DrawBar(dc, new Rect(x, barTop, width, 5), 0);
            return;
        }

        var used = 1.0 - ((double)disk.FreeBytes / disk.TotalBytes);
        var percent = context.Text(SystemMonitorFormat.Percent(used, context.Culture), 12, palette.Secondary);
        dc.DrawText(percent, new Point(x + 44, y));

        var free = context.Text(
            SystemMonitorFormat.Bytes(disk.FreeBytes, context.Labels.Units, context.Culture) + " " + context.Labels.Free,
            12,
            palette.Primary);
        dc.DrawText(free, new Point(x + width - free.Width, y));
        context.DrawBar(dc, new Rect(x, barTop, width, 5), used);
    }
}
