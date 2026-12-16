using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace SysmonProbe.Render;

/// <summary>
/// Render-cost harness: a borderless WPF window (420×900 DIP by default) that is either layered
/// (<c>AllowsTransparency=True</c>, as the product's ChildWindow) or opaque, hosting one
/// <see cref="MonitorSurface"/> repainted at 1 Hz by a <see cref="DispatcherTimer"/> (DispatcherPriority.Render).
/// Data is synthetic: the harness isolates the cost of drawing and composing the monitor, not of sampling.
/// The window does not activate and is not shown in the taskbar.
/// </summary>
internal sealed class RenderHarness
{
    private readonly MonitorSurface surface = new();
    private readonly DispatcherTimer timer;
    private readonly Window window;
    private volatile bool recording;

    public RenderHarness(bool layered, double width, double height)
    {
        this.Layered = layered;
        this.window = new Window
        {
            Title = "sysmon-probe render harness",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = layered,
            Background = layered ? MonitorSurface.Freeze(new SolidColorBrush(Color.FromArgb(0xCC, 0x1E, 0x1E, 0x1E))) : MonitorSurface.Freeze(new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E))),
            ShowInTaskbar = false,
            ShowActivated = false,
            Width = width,
            Height = height,
            Left = 40,
            Top = 40,
            Content = this.surface,
        };

        this.timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromSeconds(1) };
        this.timer.Tick += this.OnTick;
    }

    public bool Layered { get; }

    public int Frames { get; private set; }

    public long FrameTicks { get; private set; }

    public long MaxFrameTicks { get; private set; }

    /// <summary>Sets a value indicating whether frames are counted (set by the sampling thread at steady start).</summary>
    public bool Recording
    {
        set => this.recording = value;
    }

    public void Show()
    {
        this.window.Show();
        this.timer.Start();
    }

    public void Close()
    {
        this.timer.Stop();
        this.window.Close();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var start = Stopwatch.GetTimestamp();
        this.surface.Advance();
        var elapsed = Stopwatch.GetTimestamp() - start;
        if (!this.recording)
        {
            return;
        }

        this.Frames++;
        this.FrameTicks += elapsed;
        if (elapsed > this.MaxFrameTicks)
        {
            this.MaxFrameTicks = elapsed;
        }
    }
}

/// <summary>
/// Stage 1 surface prototype: one <see cref="FrameworkElement"/> with a <see cref="VisualCollection"/> of
/// <see cref="DrawingVisual"/>s, one per block (clock, disks, cpu bars, net graph, top lists, ip/ping).
/// Frozen brushes/pens; a block is redrawn only when its data changes (disks every 30 frames, ip every 60).
/// </summary>
internal sealed class MonitorSurface : FrameworkElement
{
    private const int Cores = 16;
    private const int GraphPoints = 60;
    private const double Pad = 10;

    private static readonly Brush Text = Freeze(new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xE6)));
    private static readonly Brush Dim = Freeze(new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A)));
    private static readonly Brush Bar = Freeze(new SolidColorBrush(Color.FromRgb(0x3C, 0x9E, 0xE8)));
    private static readonly Brush BarBack = Freeze(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)));
    private static readonly Pen Down = FreezePen(new Pen(new SolidColorBrush(Color.FromRgb(0x5C, 0xD6, 0x5C)), 1.5));
    private static readonly Pen Up = FreezePen(new Pen(new SolidColorBrush(Color.FromRgb(0xE8, 0x9C, 0x3C)), 1.5));
    private static readonly Typeface Face = new("Segoe UI");

    private readonly VisualCollection visuals;
    private readonly DrawingVisual clock = new();
    private readonly DrawingVisual disks = new();
    private readonly DrawingVisual cpu = new();
    private readonly DrawingVisual net = new();
    private readonly DrawingVisual topCpu = new();
    private readonly DrawingVisual topRam = new();
    private readonly DrawingVisual topGpu = new();
    private readonly DrawingVisual ip = new();
    private readonly double[] down = new double[GraphPoints];
    private readonly double[] up = new double[GraphPoints];
    private uint seed = 12345;
    private int frame;
    private int head;

    public MonitorSurface()
    {
        this.visuals = new VisualCollection(this) { this.clock, this.disks, this.cpu, this.net, this.topCpu, this.topRam, this.topGpu, this.ip };
    }

    protected override int VisualChildrenCount => this.visuals.Count;

    public static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    public void Advance()
    {
        var width = Math.Max(this.ActualWidth, 200);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        this.DrawClock(dpi);
        if (this.frame % 30 == 0)
        {
            this.DrawDisks(width, dpi);
        }

        this.DrawCpu(width);
        this.DrawNet(width);
        this.DrawTop(this.topCpu, "TOP CPU", 250, width, dpi, "%");
        this.DrawTop(this.topRam, "TOP RAM", 450, width, dpi, " MB");
        this.DrawTop(this.topGpu, "TOP GPU", 650, width, dpi, "%");
        if (this.frame % 60 == 0)
        {
            this.DrawIp(dpi);
        }

        this.frame++;
    }

    protected override Visual GetVisualChild(int index) => this.visuals[index];

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsInfinity(availableSize.Width) ? 420 : availableSize.Width,
        double.IsInfinity(availableSize.Height) ? 900 : availableSize.Height);

    private static Pen FreezePen(Pen pen)
    {
        pen.Brush.Freeze();
        pen.Freeze();
        return pen;
    }

    private static FormattedText Label(string text, double size, Brush brush, double dpi) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, brush, dpi);

    private double Next()
    {
        this.seed = (this.seed * 1664525u) + 1013904223u;
        return (this.seed >> 8) / 16777216.0;
    }

    private void DrawClock(double dpi)
    {
        using var dc = this.clock.RenderOpen();
        var now = DateTime.Now;
        dc.DrawText(Label(now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), 32, Text, dpi), new Point(Pad, Pad));
        dc.DrawText(Label(now.ToString("ddd dd MMM yyyy", CultureInfo.InvariantCulture), 12, Dim, dpi), new Point(Pad, 52));
    }

    private void DrawDisks(double width, double dpi)
    {
        using var dc = this.disks.RenderOpen();
        for (var i = 0; i < 2; i++)
        {
            var y = 76 + (i * 22);
            var used = 0.3 + (0.5 * this.Next());
            dc.DrawText(Label(i == 0 ? "C:" : "D:", 12, Text, dpi), new Point(Pad, y));
            dc.DrawRectangle(BarBack, null, new Rect(40, y + 4, width - 50 - Pad, 8));
            dc.DrawRectangle(Bar, null, new Rect(40, y + 4, (width - 50 - Pad) * used, 8));
        }
    }

    private void DrawCpu(double width)
    {
        using var dc = this.cpu.RenderOpen();
        var barWidth = (width - (2 * Pad)) / Cores;
        for (var i = 0; i < Cores; i++)
        {
            var load = this.Next();
            var x = Pad + (i * barWidth);
            dc.DrawRectangle(BarBack, null, new Rect(x + 1, 125, barWidth - 2, 40));
            dc.DrawRectangle(Bar, null, new Rect(x + 1, 125 + (40 * (1 - load)), barWidth - 2, 40 * load));
        }
    }

    private void DrawNet(double width)
    {
        this.down[this.head] = this.Next();
        this.up[this.head] = this.Next() * 0.5;
        this.head = (this.head + 1) % GraphPoints;
        using var dc = this.net.RenderOpen();
        dc.DrawGeometry(null, Down, this.Graph(this.down, width, 175, 60));
        dc.DrawGeometry(null, Up, this.Graph(this.up, width, 175, 60));
    }

    private StreamGeometry Graph(double[] ring, double width, double top, double height)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var step = (width - (2 * Pad)) / (GraphPoints - 1);
            for (var i = 0; i < GraphPoints; i++)
            {
                var v = ring[(this.head + i) % GraphPoints];
                var p = new Point(Pad + (i * step), top + (height * (1 - v)));
                if (i == 0)
                {
                    ctx.BeginFigure(p, false, false);
                }
                else
                {
                    ctx.LineTo(p, true, false);
                }
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private void DrawTop(DrawingVisual visual, string title, double top, double width, double dpi, string unit)
    {
        using var dc = visual.RenderOpen();
        dc.DrawText(Label(title, 12, Dim, dpi), new Point(Pad, top));
        for (var i = 0; i < 10; i++)
        {
            var y = top + 18 + (i * 17);
            dc.DrawText(Label("process" + i.ToString(CultureInfo.InvariantCulture) + ".exe", 12, Text, dpi), new Point(Pad, y));
            var value = (this.Next() * 100).ToString("0.0", CultureInfo.InvariantCulture) + unit;
            var ft = Label(value, 12, Text, dpi);
            dc.DrawText(ft, new Point(width - Pad - ft.Width, y));
        }
    }

    private void DrawIp(double dpi)
    {
        using var dc = this.ip.RenderOpen();
        dc.DrawText(Label("LAN 192.168.1.10   WAN n/a   ping 12 ms", 12, Text, dpi), new Point(Pad, 850));
    }
}
