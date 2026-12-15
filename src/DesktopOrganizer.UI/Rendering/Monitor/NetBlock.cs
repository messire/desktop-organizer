using System.Windows.Media;
using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>
/// Mirrored upload (above) / download (below) graph of the last <see cref="HistoryLength"/> seconds, with the current
/// rates in a band across the middle: like the reference skin, the graph stops at the band's two rules, so the text
/// never sits on the curves. The history is a ring buffer advanced once per network sample
/// (<see cref="SystemMetricsSnapshot.NetSequence"/> changed) — not per snapshot, since other sections publish too and
/// would otherwise compress the time axis; a flat (all-zero) history that stays flat does not redraw.
/// </summary>
internal sealed class NetBlock(SystemMonitorSlot slot) : SystemMonitorBlock(slot)
{
    /// <summary>Number of points (seconds) in the graph.</summary>
    public const int HistoryLength = 60;

    private const double MinScale = 32 * 1024;
    private const double RateStep = 102.4;

    /// <summary>Height of the middle band that carries the rate labels, in design units.</summary>
    private const double BandHeight = 18;

    private readonly double[] _down = new double[HistoryLength];
    private readonly double[] _up = new double[HistoryLength];
    private int _head;
    private int _count;
    private bool _has;
    private long _downStep;
    private long _upStep;

    // NetSequence of the last point pushed; -1 so the very first snapshot always seeds the history.
    private long _sequence = -1;

    /// <inheritdoc />
    protected override bool Observe(SystemMetricsSnapshot snapshot, DateTime now, bool snapshotChanged, SystemMonitorDrawContext context)
    {
        if (!snapshotChanged)
        {
            return false;
        }

        var sequence = snapshot.NetSequence;
        var hasNet = snapshot.HasNet;
        if (sequence == _sequence && hasNet == _has)
        {
            // Another section published: no new network sample, nothing to add or redraw here.
            return false;
        }

        var wasFlat = IsFlat();
        var hadValue = _has;
        _has = hasNet;
        if (sequence != _sequence)
        {
            _sequence = sequence;
            Push(_has ? snapshot.NetDownBytesPerSecond : 0, _has ? snapshot.NetUpBytesPerSecond : 0);
        }

        if (_count == 0)
        {
            return hadValue != _has;
        }

        var downStep = (long)(_down[(_head + _count - 1) % HistoryLength] / RateStep);
        var upStep = (long)(_up[(_head + _count - 1) % HistoryLength] / RateStep);
        var textChanged = downStep != _downStep || upStep != _upStep;
        _downStep = downStep;
        _upStep = upStep;
        return !(wasFlat && IsFlat() && hadValue == _has && !textChanged);
    }

    /// <inheritdoc />
    protected override void Draw(DrawingContext dc, SystemMonitorDrawContext context)
    {
        DrawChrome(dc, context);
        if (!_has)
        {
            DrawNotAvailable(dc, context);
            return;
        }

        var palette = context.Palette;
        var bounds = Slot.Bounds;
        var left = bounds.X + 8;
        var width = bounds.Width - 16;
        var mid = bounds.Y + (bounds.Height / 2);
        var bandTop = mid - (BandHeight / 2);
        var bandBottom = mid + (BandHeight / 2);
        var half = Math.Max(1, (bounds.Height / 2) - 10 - (BandHeight / 2));

        var max = MinScale;
        for (var i = 0; i < _count; i++)
        {
            max = Math.Max(max, Math.Max(_down[(_head + i) % HistoryLength], _up[(_head + i) % HistoryLength]));
        }

        dc.DrawLine(palette.GraphGuidePen, new Point(left, bandTop), new Point(left + width, bandTop));
        dc.DrawLine(palette.GraphGuidePen, new Point(left, bandBottom), new Point(left + width, bandBottom));
        DrawSeries(dc, _up, new Point(left, bandTop), width, -half / max, palette.UpFill, palette.UpPen);
        DrawSeries(dc, _down, new Point(left, bandBottom), width, half / max, palette.DownFill, palette.DownPen);
        DrawRates(dc, context, left, width, mid);
    }

    private void DrawSeries(DrawingContext dc, double[] series, Point origin, double width, double scale, Brush fill, Pen pen)
    {
        if (_count < 2)
        {
            return;
        }

        var step = width / (HistoryLength - 1);
        var offset = HistoryLength - _count;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(origin.X + (offset * step), origin.Y), true, true);
            for (var i = 0; i < _count; i++)
            {
                var value = series[(_head + i) % HistoryLength];
                ctx.LineTo(new Point(origin.X + ((offset + i) * step), origin.Y + (value * scale)), true, false);
            }

            ctx.LineTo(new Point(origin.X + width, origin.Y), true, false);
        }

        geometry.Freeze();
        dc.DrawGeometry(fill, pen, geometry);
    }

    private void DrawRates(DrawingContext dc, SystemMonitorDrawContext context, double left, double width, double mid)
    {
        var palette = context.Palette;
        var up = context.Text(SystemMonitorFormat.Bytes(_up[(_head + _count - 1) % HistoryLength], context.Labels.Units, context.Culture), 12, palette.Primary);
        var down = context.Text(SystemMonitorFormat.Bytes(_down[(_head + _count - 1) % HistoryLength], context.Labels.Units, context.Culture), 12, palette.Primary);
        var upLabel = context.Label(context.Labels.Up, 12, palette.Secondary, bold: true);
        var downLabel = context.Label(context.Labels.Down, 12, palette.Secondary, bold: true);
        var y = mid - (upLabel.Height / 2);

        var x = left;
        dc.DrawText(upLabel, new Point(x, y));
        x += upLabel.Width + 6;
        dc.DrawEllipse(palette.Caution, null, new Point(x + 3, mid), 3, 3);
        dc.DrawText(up, new Point(x + 12, y));

        var right = left + width;
        dc.DrawText(downLabel, new Point(right - downLabel.Width, y));
        right -= downLabel.Width + 6;
        dc.DrawEllipse(palette.Accent, null, new Point(right - 3, mid), 3, 3);
        dc.DrawText(down, new Point(right - 12 - down.Width, y));
    }

    private void Push(double down, double up)
    {
        if (_count < HistoryLength)
        {
            var index = (_head + _count) % HistoryLength;
            _down[index] = down;
            _up[index] = up;
            _count++;
            return;
        }

        _down[_head] = down;
        _up[_head] = up;
        _head = (_head + 1) % HistoryLength;
    }

    private bool IsFlat()
    {
        for (var i = 0; i < _count; i++)
        {
            if (_down[i] != 0 || _up[i] != 0)
            {
                return false;
            }
        }

        return true;
    }
}
