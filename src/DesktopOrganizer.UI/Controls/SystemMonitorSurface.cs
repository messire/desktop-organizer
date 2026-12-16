using System.Globalization;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.UI.Interaction;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Rendering.Monitor;
using DesktopOrganizer.UI.Theming;

namespace DesktopOrganizer.UI.Controls;

/// <summary>
/// The system monitor's drawing surface (docs/PLANS/system-monitor-plan.md §1.1): a <see cref="FrameworkElement"/> that
/// owns one <see cref="DrawingVisual"/> per enabled block and nothing else — no bindings, no <c>ItemsControl</c>, no
/// animations. While started, a ~1 Hz <see cref="DispatcherTimer"/> (re-aligned to the next second boundary on every tick, so the clock never skips a second) at <see cref="DispatcherPriority.Render"/> copies the
/// latest metrics into one reused <see cref="SystemMetricsSnapshot"/>; every block then decides for itself whether its
/// data changed and redraws only if so (<see cref="TotalRedrawCount"/> exposes that for tests). Brushes and pens are
/// frozen and come from the application's theme resources; the whole strip is laid out in design units and scaled
/// uniformly to the element's size; a widget's design first takes the element's proportions, so nothing is distorted.
/// </summary>
public sealed class SystemMonitorSurface : FrameworkElement
{
    /// <summary>What a value shows until the first metrics snapshot has arrived (instead of "not available").</summary>
    internal const string PendingText = "--";

    private const int TickMarginMs = 20;

    private readonly VisualCollection _visuals;
    private readonly SystemMetricsSnapshot _snapshot = new();
    private readonly List<SystemMonitorBlock> _blocks = [];
    private SystemMonitorDrawContext? _context;
    private SystemMonitorLabels _labels = SystemMonitorLabels.Default;
    private CultureInfo _culture = CultureInfo.CurrentUICulture;
    private IReadOnlyList<string> _blockNames = [];
    private bool _showWanIp;
    private string? _widgetKey;
    private SystemMonitorAppearance _appearance = SystemMonitorAppearance.Theme;
    private SystemMonitorLayoutPlan? _plan;
    private Size _stretch;
    private Size _designSize = new(16, SystemMonitorLayout.DesignHeight);
    private double _pixelsPerDip = 1.0;
    private DispatcherTimer? _timer;
    private ISystemMetricsService? _metrics;
    private long _version;
    private bool _awaitingFirst;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMonitorSurface"/> class.
    /// </summary>
    public SystemMonitorSurface()
    {
        _visuals = new VisualCollection(this);
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;
    }

    /// <summary>Raised when the colors were resolved anew (theme switch, own appearance changed), for the widget frame around this surface.</summary>
    internal event Action<SystemMonitorPalette>? PaletteChanged;

    /// <summary>Gets or sets how theme resources are resolved; the default reads <see cref="Application.Resources"/>. Tests inject their own.</summary>
    internal Func<string, object?> ResourceLookup { get; set; } = DefaultLookup;

    /// <summary>Gets the total number of block redraws so far.</summary>
    internal int TotalRedrawCount => _blocks.Sum(b => b.RedrawCount);

    /// <summary>Gets the names of the blocks currently drawn, in drawing order.</summary>
    internal IReadOnlyList<string> ActiveBlocks => [.. _blocks.Select(b => b.Name)];

    /// <summary>Gets the size of the whole strip in design units; the element's natural size.</summary>
    internal Size DesignSize => _designSize;

    /// <inheritdoc />
    protected override int VisualChildrenCount => _visuals.Count;

    /// <summary>The delay until just after the next whole second of <paramref name="now"/> (a small margin keeps the tick from landing early).</summary>
    /// <param name="now">The current local time.</param>
    /// <returns>An interval between about 20 ms and 1.02 s.</returns>
    internal static TimeSpan NextTickInterval(DateTime now)
        => TimeSpan.FromMilliseconds(1000 + TickMarginMs - now.Millisecond);

    /// <summary>The scale from design units to DIP at <paramref name="size"/>.</summary>
    /// <param name="size">The element's size.</param>
    /// <returns>The uniform scale, or 0 while there is no size.</returns>
    internal double ScaleFor(Size size)
        => size.Width <= 0 || size.Height <= 0 || _designSize.Width <= 0
            ? 0
            : Math.Min(size.Width / _designSize.Width, size.Height / _designSize.Height);

    /// <summary>Returns how many times the block named <paramref name="block"/> was drawn (0 if it is not shown).</summary>
    /// <param name="block">Canonical block name.</param>
    /// <returns>The redraw count.</returns>
    internal int GetRedrawCount(string block)
        => _blocks.FirstOrDefault(b => string.Equals(b.Name, block, StringComparison.Ordinal))?.RedrawCount ?? 0;

    /// <summary>Replaces the enabled blocks; names this build does not know are skipped, the persisted order is kept.</summary>
    /// <param name="blocks">Persisted block names.</param>
    /// <param name="showWanIp">Whether the address block shows the WAN line.</param>
    /// <param name="widgetKey">The one widget this surface shows (see <see cref="SystemMonitorLayout.BuildWidgets"/>), or <see langword="null"/> for the whole strip.</param>
    internal void Configure(IEnumerable<string> blocks, bool showWanIp, string? widgetKey = null)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        _blockNames = SystemMonitorBlockNames.Normalize(blocks);
        _showWanIp = showWanIp;
        _widgetKey = widgetKey;
        RebuildBlocks();
    }

    /// <summary>Applies the monitor's own colors and card opacity; every block redraws at once when they changed.</summary>
    /// <param name="appearance">The appearance.</param>
    internal void SetAppearance(SystemMonitorAppearance appearance)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        if (Equals(appearance, _appearance))
        {
            return;
        }

        _appearance = appearance;
        InvalidateContext();
        RefreshNow();
    }

    /// <summary>Sets the localized texts; redraws every block on the next refresh.</summary>
    /// <param name="labels">The labels.</param>
    /// <param name="culture">The culture used for numbers and dates.</param>
    internal void SetLabels(SystemMonitorLabels labels, CultureInfo culture)
    {
        _labels = labels;
        _culture = culture;
        InvalidateContext();
    }

    /// <summary>Starts the 1 Hz refresh from <paramref name="metrics"/>; a second call replaces the source.</summary>
    /// <param name="metrics">The shared metrics source (leases are held by the caller).</param>
    internal void Start(ISystemMetricsService metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        _metrics = metrics;
        _version = 0;
        _awaitingFirst = true;
        InvalidateContext();
        _timer ??= CreateTimer();
        _timer.Start();
        SetPulse(true);
        OnTick(this, EventArgs.Empty);
    }

    /// <summary>Stops the refresh timer. The last drawing stays.</summary>
    internal void Stop()
    {
        _timer?.Stop();
        _metrics = null;
        SetPulse(false);
    }

    /// <summary>
    /// Updates every block from <paramref name="snapshot"/> (what one timer tick does after copying the latest values);
    /// a block whose data did not change does not redraw.
    /// </summary>
    /// <param name="snapshot">The latest metrics.</param>
    /// <param name="now">The current local time.</param>
    /// <param name="snapshotChanged">Whether <paramref name="snapshot"/> is newer than at the previous call.</param>
    internal void Refresh(SystemMetricsSnapshot snapshot, DateTime now, bool snapshotChanged)
    {
        var context = EnsureContext();
        foreach (var block in _blocks)
        {
            block.Update(snapshot, now, snapshotChanged, context);
        }
    }

    /// <inheritdoc />
    protected override Visual GetVisualChild(int index) => _visuals[index];

    /// <inheritdoc />
    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);

        // Nothing visible: keeps the gaps between the texts hit-testable (drag, context menu) when no card is drawn.
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
        => new(
            double.IsInfinity(availableSize.Width) ? _designSize.Width : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? _designSize.Height : availableSize.Height);

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        ApplyScale(finalSize);
        return finalSize;
    }

    /// <inheritdoc />
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _pixelsPerDip = newDpi.PixelsPerDip;
        InvalidateContext();
        RefreshNow();
    }

    private static object? DefaultLookup(string key) => Application.Current?.TryFindResource(key);

    private DispatcherTimer CreateTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += OnTick;
        return timer;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_metrics is null)
        {
            return;
        }

        var changed = _metrics.TryCopyLatest(_snapshot, ref _version);
        if (_awaitingFirst && _snapshot.Version > 0)
        {
            // The first valid snapshot: from now on a missing value really is "not available".
            _awaitingFirst = false;
            InvalidateContext();
        }

        var now = DateTime.Now;
        Refresh(_snapshot, now, changed);

        // Realign to the next second boundary so a drifting 1 s period can never skip a displayed second.
        if (_timer is not null)
        {
            _timer.Interval = NextTickInterval(DateTime.Now);
        }
    }

    private void RefreshNow() => Refresh(_snapshot, DateTime.Now, false);

    private SystemMonitorDrawContext EnsureContext()
    {
        // A theme switch replaces the dictionary, so the resolved text brush changes identity.
        if (_context is not null && !ReferenceEquals(_context.Palette.Token, ResourceLookup(ThemeKeys.TextPrimary)))
        {
            InvalidateContext();
        }

        if (_context is null)
        {
            if (PresentationSource.FromVisual(this) is not null)
            {
                _pixelsPerDip = PanelWindowCoordinates.PixelsPerDip(this);
            }

            var palette = SystemMonitorPalette.Create(ResourceLookup, appearance: _appearance);
            _context = new SystemMonitorDrawContext(palette, _awaitingFirst ? _labels with { NotAvailable = PendingText } : _labels, _culture, _pixelsPerDip)
            {
                HasMap = _blockNames.Contains(SystemMonitorBlockNames.Map),
                ShowWanIp = _showWanIp,
                DrawsCards = _widgetKey is null,
            };
            foreach (var block in _blocks)
            {
                block.Invalidate();
            }

            PaletteChanged?.Invoke(palette);
        }

        return _context;
    }

    private void InvalidateContext() => _context = null;

    private void SetPulse(bool animating)
    {
        foreach (var block in _blocks)
        {
            (block as MapBlock)?.SetAnimating(animating);
        }
    }

    private void RebuildBlocks()
    {
        foreach (var block in _blocks)
        {
            (block as MapBlock)?.StopPulse();
        }

        _visuals.Clear();
        _blocks.Clear();
        var plan = _widgetKey is null
            ? SystemMonitorLayout.Build(_blockNames, _showWanIp)
            : SystemMonitorLayout.BuildWidgets(_blockNames, _showWanIp).FirstOrDefault(w => w.Key == _widgetKey)?.Plan
              ?? SystemMonitorLayout.Build([], _showWanIp);
        _plan = plan;
        _stretch = default;
        _designSize = plan.DesignSize;
        foreach (var slot in plan.Slots)
        {
            var block = CreateBlock(slot);
            (block as MapBlock)?.SetAnimating(_metrics is not null);
            _blocks.Add(block);
            _visuals.Add(block.Visual);
        }

        InvalidateContext();
        ApplyScale(new Size(ActualWidth, ActualHeight));
        InvalidateMeasure();
    }

    private SystemMonitorBlock CreateBlock(SystemMonitorSlot slot) => slot.Name switch
    {
        SystemMonitorBlockNames.Clock => new ClockBlock(slot),
        SystemMonitorBlockNames.Disks => new DisksBlock(slot),
        SystemMonitorBlockNames.Cpu => new CpuBlock(slot),
        SystemMonitorBlockNames.Net => new NetBlock(slot),
        SystemMonitorBlockNames.TopCpu => new TopListBlock(slot, TopListKind.Cpu),
        SystemMonitorBlockNames.TopGpu => new TopListBlock(slot, TopListKind.Gpu),
        SystemMonitorBlockNames.TopRam => new TopListBlock(slot, TopListKind.Ram),
        SystemMonitorBlockNames.Ip => new IpBlock(slot, _showWanIp),
        SystemMonitorBlockNames.Ping => new PingBlock(slot),
        _ => new MapBlock(slot),
    };

    private void ApplyScale(Size size)
    {
        var scale = ScaleFor(size);
        if (scale <= 0)
        {
            return;
        }

        var transform = new MatrixTransform(scale, 0, 0, scale, 0, 0);
        transform.Freeze();
        foreach (var block in _blocks)
        {
            block.Visual.Transform = transform;
        }

        // A widget window may have any proportions: its design takes the room the uniform scale leaves on one axis.
        if (_widgetKey is not null && _plan is not null)
        {
            ApplyStretch(_plan, new Size(Spare(size.Width / scale, _designSize.Width), Spare(size.Height / scale, _designSize.Height)));
        }

        static double Spare(double available, double design) => available - design < 0.01 ? 0 : available - design;
    }

    private void ApplyStretch(SystemMonitorLayoutPlan plan, Size extra)
    {
        if (extra == _stretch)
        {
            return;
        }

        _stretch = extra;
        var slots = SystemMonitorLayout.Stretch(plan, extra).Slots;
        var drawn = false;
        for (var i = 0; i < _blocks.Count; i++)
        {
            _blocks[i].MoveTo(slots[i]);
            drawn |= _blocks[i].RedrawCount > 0;
        }

        // Follow the resize at once instead of with the next tick; blocks that never had data wait for their first one.
        if (drawn)
        {
            var context = EnsureContext();
            foreach (var block in _blocks)
            {
                block.Redraw(context);
            }
        }
    }
}
