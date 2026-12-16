using System.Windows.Media;
using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>Which process ranking a <see cref="TopListBlock"/> shows.</summary>
internal enum TopListKind
{
    /// <summary>By CPU share; the header shows the machine's total CPU load.</summary>
    Cpu,

    /// <summary>By GPU utilisation.</summary>
    Gpu,

    /// <summary>By private working set; the header shows the sum of the listed processes.</summary>
    Ram,
}

/// <summary>A header (title, total, usage bar) and ten rows of process name and value.</summary>
internal sealed class TopListBlock : SystemMonitorBlock
{
    private static readonly Lazy<double> PhysicalMemory = new(
        () => Math.Max(1, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes));

    private readonly TopListKind _kind;
    private readonly string[] _names = new string[SystemMetricsSnapshot.TopCount];
    private readonly double[] _values = new double[SystemMetricsSnapshot.TopCount];
    private readonly long[] _steps = new long[SystemMetricsSnapshot.TopCount];
    private bool _has;
    private int _count;
    private bool _hasHeader;
    private double _header;
    private double _headerTotal;
    private long _headerStep = -1;
    private TranslateTransform? _iconTransform;

    /// <summary>
    /// Initializes a new instance of the <see cref="TopListBlock"/> class.
    /// </summary>
    /// <param name="slot">Where the block draws.</param>
    /// <param name="kind">The ranking to show.</param>
    public TopListBlock(SystemMonitorSlot slot, TopListKind kind)
        : base(slot)
    {
        _kind = kind;
        Array.Fill(_names, string.Empty);
    }

    /// <inheritdoc />
    protected override bool Observe(SystemMetricsSnapshot snapshot, DateTime now, bool snapshotChanged, SystemMonitorDrawContext context)
    {
        var (list, has) = _kind switch
        {
            TopListKind.Cpu => (snapshot.TopCpu, snapshot.HasTopCpu),
            TopListKind.Gpu => (snapshot.TopGpu, snapshot.HasTopGpu),
            _ => (snapshot.TopRam, snapshot.HasTopRam),
        };

        var changed = _has != has;
        _has = has;
        var count = has ? list.Count : 0;
        changed |= _count != count;
        _count = count;

        var sum = 0.0;
        for (var i = 0; i < count; i++)
        {
            var name = list.NameAt(i);
            var value = list.ValueAt(i);
            var step = Step(value);
            sum += value;
            if (!string.Equals(_names[i], name, StringComparison.Ordinal) || _steps[i] != step)
            {
                _names[i] = name;
                _steps[i] = step;
                changed = true;
            }

            _values[i] = value;
        }

        return ObserveHeader(snapshot, sum) || changed;
    }

    /// <inheritdoc />
    protected override void Draw(DrawingContext dc, SystemMonitorDrawContext context)
    {
        DrawChrome(dc, context);
        var palette = context.Palette;
        var bounds = Slot.Bounds;
        var x = bounds.X + 8;
        var width = bounds.Width - 16;

        var title = _kind switch
        {
            TopListKind.Cpu => context.Labels.TopCpu,
            TopListKind.Gpu => context.Labels.TopGpu,
            _ => context.Labels.TopRam,
        };
        DrawIcon(dc, palette, x, bounds.Y + 9);
        dc.DrawText(context.Label(title, 13, palette.Primary, bold: true), new Point(x + MonitorIcons.Size + 6, bounds.Y + 8));
        DrawHeaderValue(dc, context, x, width, bounds.Y + 8);

        var rowsTop = bounds.Y + 44;
        if (!_has)
        {
            var na = context.Label(context.Labels.NotAvailable, 12, palette.Secondary);
            dc.DrawText(na, new Point(x + ((width - na.Width) / 2), rowsTop + 8));
            return;
        }

        var rowHeight = (bounds.Bottom - 6 - rowsTop) / SystemMetricsSnapshot.TopCount;
        for (var i = 0; i < SystemMetricsSnapshot.TopCount; i++)
        {
            var y = rowsTop + (i * rowHeight);
            var filled = i < _count;
            var valueText = context.Text(filled ? FormatValue(_values[i], context) : FormatValue(0, context), 12, filled ? palette.Primary : palette.Secondary);
            dc.DrawText(valueText, new Point(x + width - valueText.Width, y));
            var name = context.Text(filled ? _names[i] : "---", 12, filled ? palette.Primary : palette.Secondary, maxWidth: width - valueText.Width - 8);
            dc.DrawText(name, new Point(x, y));
        }
    }

    private void DrawIcon(DrawingContext dc, SystemMonitorPalette palette, double x, double y)
    {
        if (_iconTransform is null)
        {
            _iconTransform = new TranslateTransform(x, y);
            _iconTransform.Freeze();
        }

        var icon = _kind switch
        {
            TopListKind.Cpu => MonitorIcons.Cpu,
            TopListKind.Gpu => MonitorIcons.Gpu,
            _ => MonitorIcons.Ram,
        };
        dc.PushTransform(_iconTransform);
        dc.DrawGeometry(null, palette.IconPen, icon);
        dc.Pop();
    }

    private bool ObserveHeader(SystemMetricsSnapshot snapshot, double sum)
    {
        var hasHeader = _kind switch
        {
            TopListKind.Cpu => snapshot.HasCpu,
            TopListKind.Gpu => false,
            _ => snapshot.HasMemory || snapshot.HasTopRam,
        };
        var header = _kind switch
        {
            TopListKind.Cpu => snapshot.TotalCpuUsage,
            _ => snapshot.HasMemory ? snapshot.MemoryUsedBytes : sum, // machine-wide used RAM; the listed sum is the fallback
        };

        // Fallback (no machine figures): the listed processes' sum against this process's view of physical memory.
        var total = _kind == TopListKind.Ram && snapshot.HasMemory ? snapshot.MemoryTotalBytes : PhysicalMemory.Value;
        var step = hasHeader ? Step(header) : -1;
        var changed = hasHeader != _hasHeader || step != _headerStep || (_kind == TopListKind.Ram && total != _headerTotal);
        _hasHeader = hasHeader;
        _headerTotal = total;
        _header = header;
        _headerStep = step;
        return changed;
    }

    private void DrawHeaderValue(DrawingContext dc, SystemMonitorDrawContext context, double x, double width, double y)
    {
        if (!_hasHeader)
        {
            return;
        }

        var palette = context.Palette;
        var load = _kind == TopListKind.Cpu ? _header : Math.Clamp(_header / _headerTotal, 0, 1);
        var text = context.Text(FormatValue(_header, context), 13, palette.LoadBrush(load), bold: true);
        dc.DrawText(text, new Point(x + width - text.Width, y));
        context.DrawBar(dc, new Rect(x, y + 22, width, 4), load);
    }

    private string FormatValue(double value, SystemMonitorDrawContext context)
        => _kind == TopListKind.Ram
            ? SystemMonitorFormat.Bytes(value, context.Labels.Units, context.Culture)
            : SystemMonitorFormat.Percent(value, context.Culture);

    private long Step(double value)
        => _kind == TopListKind.Ram ? (long)(value / (1024 * 1024 / 10.0)) : SystemMonitorFormat.Tenths(value);
}
