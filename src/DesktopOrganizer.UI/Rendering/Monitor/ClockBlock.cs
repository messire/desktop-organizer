using System.Globalization;
using System.Windows.Media;
using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>Time of day (redrawn each second) and the long date (rebuilt once a day).</summary>
internal sealed class ClockBlock(SystemMonitorSlot slot) : SystemMonitorBlock(slot)
{
    private long _lastSecondTicks = -1;
    private DateTime _lastDate = DateTime.MinValue;
    private string _time = string.Empty;
    private string _date = string.Empty;

    /// <inheritdoc />
    protected override bool Observe(SystemMetricsSnapshot snapshot, DateTime now, bool snapshotChanged, SystemMonitorDrawContext context)
    {
        var second = now.Ticks / TimeSpan.TicksPerSecond;
        if (second == _lastSecondTicks)
        {
            return false;
        }

        _lastSecondTicks = second;
        _time = now.ToString("T", context.Culture);
        if (now.Date != _lastDate)
        {
            _lastDate = now.Date;
            _date = now.ToString("D", context.Culture);
        }

        return true;
    }

    /// <inheritdoc />
    protected override void Draw(DrawingContext dc, SystemMonitorDrawContext context)
    {
        DrawChrome(dc, context);
        var bounds = Slot.Bounds;
        var time = context.Text(_time, 34, context.Palette.Primary, bold: true, maxWidth: bounds.Width - 12);
        var date = context.Text(_date, 13, context.Palette.Secondary, maxWidth: bounds.Width - 12);
        var total = time.Height + date.Height;
        var top = bounds.Y + Math.Max(2, (bounds.Height - total) / 2);
        dc.DrawText(time, new Point(bounds.X + ((bounds.Width - time.Width) / 2), top));
        dc.DrawText(date, new Point(bounds.X + ((bounds.Width - date.Width) / 2), top + time.Height));
    }
}
