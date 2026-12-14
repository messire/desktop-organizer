using System.Globalization;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.UI.Interaction;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Rendering.Monitor;
using DesktopOrganizer.UI.Services;

namespace DesktopOrganizer.UI.Views;

/// <summary>
/// The system monitor window (ADR-007's "own window type" pattern, not a <c>ChildWindow</c>): a layered, tool-window,
/// no-activate top-level window that is embedded into the desktop layer exactly as fence panels are —
/// <c>EmbedInDesktop</c> (which applies <c>WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE</c>), the desktop-band keeper of ADR-049
/// for the top-level layout of Windows 11 24H2+, and the per-monitor desktop-DIP geometry adapter of ADR-037. It is
/// moved by dragging anywhere on the strip and resized by the corner grip; both are blocked while the layout is
/// locked. Geometry is reported to the manager only when a gesture ends.
/// </summary>
public partial class SystemMonitorWindow : Window, ISystemMonitorView
{
    private readonly IDesktopIntegrationService _desktopIntegration;
    private readonly IDesktopScaleProvider _desktopScale;
    private readonly IMonitorService _monitors;
    private readonly ISystemMetricsService _metrics;
    private readonly ILocalizationService _localization;
    private readonly ILayoutEditModeService _layoutEditMode;
    private readonly DesktopBandKeeper _bandKeeper;

    private SystemMonitorState _state = new();
    private Rect _desktopBounds;
    private bool _running;
    private bool _cleanedUp;

    private bool _dragging;
    private bool _resizing;
    private Point _gestureStart;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMonitorWindow"/> class.
    /// </summary>
    /// <param name="desktopIntegration">Embeds the window in the desktop layer and keeps it in the desktop band.</param>
    /// <param name="desktopScale">Per-monitor DPI snapshot provider (ADR-037).</param>
    /// <param name="monitors">Monitor topology for placement and re-clamping.</param>
    /// <param name="metrics">The shared metrics source the surface polls.</param>
    /// <param name="localization">Source of the surface's labels.</param>
    /// <param name="layoutEditMode">Layout lock: moving and resizing are blocked while it is on.</param>
    internal SystemMonitorWindow(
        IDesktopIntegrationService desktopIntegration,
        IDesktopScaleProvider desktopScale,
        IMonitorService monitors,
        ISystemMetricsService metrics,
        ILocalizationService localization,
        ILayoutEditModeService layoutEditMode)
    {
        _desktopIntegration = desktopIntegration;
        _desktopScale = desktopScale;
        _monitors = monitors;
        _metrics = metrics;
        _localization = localization;
        _layoutEditMode = layoutEditMode;
        InitializeComponent();

        _bandKeeper = new DesktopBandKeeper(this, desktopIntegration);
        _bandKeeper.Attach();

        Surface.MouseLeftButtonDown += OnSurfaceMouseDown;
        Surface.MouseMove += OnSurfaceMouseMove;
        Surface.MouseLeftButtonUp += OnSurfaceMouseUp;
        Surface.LostMouseCapture += OnLostCapture;
        ResizeGrip.MouseLeftButtonDown += OnGripMouseDown;
        ResizeGrip.MouseMove += OnGripMouseMove;
        ResizeGrip.MouseLeftButtonUp += OnGripMouseUp;
        ResizeGrip.LostMouseCapture += OnLostCapture;

        _monitors.MonitorsChanged += OnMonitorsChanged;
        _localization.CultureChanged += OnCultureChanged;
    }

    /// <inheritdoc />
    public event Action<SystemMonitorGeometry>? GeometryChanged;

    /// <inheritdoc />
    public void Initialize(SystemMonitorState state)
    {
        _state = state;
        ApplyConfiguration(state);
        _desktopBounds = SystemMonitorPlacement.Resolve(state.Geometry, Surface.DesignSize, _monitors);
        PanelWindowCoordinates.WriteDesktopBounds(this, _desktopBounds, _desktopScale.Current);
    }

    /// <inheritdoc />
    public void UpdateConfiguration(SystemMonitorState state)
    {
        _state = state with { Geometry = _state.Geometry };
        ApplyConfiguration(state);
    }

    /// <inheritdoc />
    public void Present()
    {
        Show();
        if (!_running)
        {
            _running = true;
            Surface.Start(_metrics);
        }
    }

    /// <inheritdoc />
    public void Suspend()
    {
        if (_running)
        {
            _running = false;
            Surface.Stop();
        }

        EndGestures();
        Hide();
    }

    /// <inheritdoc />
    public bool ReassertAfterShellRestart()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return true;
        }

        if (!_desktopIntegration.IsWindowAlive(hwnd))
        {
            // The WorkerW parent died with Explorer, and the window with it: WPF never saw a close.
            CleanUp();
            return false;
        }

        _desktopIntegration.EmbedInDesktop(hwnd);
        _desktopScale.ReportPanelWindow(hwnd);
        _bandKeeper.Reassert();
        return true;
    }

    /// <inheritdoc />
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        _desktopIntegration.EmbedInDesktop(hwnd);
        _desktopScale.ReportPanelWindow(hwnd);
    }

    /// <inheritdoc />
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        // WPF rescales Left/Top/Width/Height for the new monitor DPI; put the desktop-DIP geometry back through the
        // adapter once the move settles (same deferral as ChildWindow.OnDpiChanged).
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!_dragging && !_resizing && !_cleanedUp)
            {
                _desktopScale.Refresh();
                PanelWindowCoordinates.WriteDesktopBounds(this, _desktopBounds, _desktopScale.Current);
            }
        }));
    }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        CleanUp();
        base.OnClosed(e);
    }

    private void ApplyConfiguration(SystemMonitorState state)
    {
        Surface.Configure(state.Blocks, state.WanIp);
        Surface.SetLabels(SystemMonitorLabels.FromLocalization(_localization), _localization.CurrentCulture);
    }

    private void CleanUp()
    {
        if (_cleanedUp)
        {
            return;
        }

        _cleanedUp = true;
        _monitors.MonitorsChanged -= OnMonitorsChanged;
        _localization.CultureChanged -= OnCultureChanged;
        if (_running)
        {
            _running = false;
            Surface.Stop();
        }
    }

    private void OnCultureChanged(object? sender, CultureChangedEventArgs e)
        => Dispatcher.BeginInvoke(new Action(() => ApplyConfiguration(_state)));

    private void OnMonitorsChanged()
        => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_cleanedUp || _dragging || _resizing)
            {
                return;
            }

            var resolved = SystemMonitorPlacement.Resolve(_state.Geometry, Surface.DesignSize, _monitors);
            if (resolved == _desktopBounds)
            {
                return;
            }

            _desktopBounds = resolved;
            PanelWindowCoordinates.WriteDesktopBounds(this, resolved, _desktopScale.Current);
            ReportGeometry();
        }));

    private bool CanChangeLayout() => !_layoutEditMode.IsLayoutLocked;

    private void OnSurfaceMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!CanChangeLayout() || e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        _dragging = true;
        _gestureStart = e.GetPosition(this);
        Surface.CaptureMouse();
        e.Handled = true;
    }

    private void OnSurfaceMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        // The cursor's position inside the window is stable while the window follows it, so the delta against the
        // press point is exactly how far the window still has to move.
        var current = e.GetPosition(this);
        var delta = current - _gestureStart;
        var bounds = PanelWindowCoordinates.ReadDesktopBounds(this, _desktopScale.Current);
        _desktopBounds = new Rect(bounds.X + delta.X, bounds.Y + delta.Y, bounds.Width, bounds.Height);
        PanelWindowCoordinates.WriteDesktopPosition(this, _desktopBounds.TopLeft, _desktopScale.Current);
    }

    private void OnSurfaceMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            FinishGesture(Surface);
        }
    }

    private void OnGripMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!CanChangeLayout() || e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        _resizing = true;
        _gestureStart = e.GetPosition(ResizeGrip);
        ResizeGrip.CaptureMouse();
        e.Handled = true;
    }

    private void OnGripMouseMove(object sender, MouseEventArgs e)
    {
        if (!_resizing)
        {
            return;
        }

        var delta = e.GetPosition(ResizeGrip) - _gestureStart;
        Width = Math.Max(SystemMonitorPlacement.MinWidth, ActualWidth + delta.X);
        Height = Math.Max(SystemMonitorPlacement.MinHeight, ActualHeight + delta.Y);
    }

    private void OnGripMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_resizing)
        {
            FinishGesture(ResizeGrip);
        }
    }

    private void OnLostCapture(object sender, MouseEventArgs e)
    {
        // Capture taken away mid-gesture (another window grabbed the mouse): commit what the user has so far.
        if (_dragging || _resizing)
        {
            CommitGesture();
        }
    }

    private void FinishGesture(UIElement owner)
    {
        CommitGesture();
        owner.ReleaseMouseCapture();
    }

    private void CommitGesture()
    {
        EndGestures();
        _desktopBounds = PanelWindowCoordinates.ReadDesktopBounds(this, _desktopScale.Current);
        ReportGeometry();
    }

    private void EndGestures()
    {
        _dragging = false;
        _resizing = false;
    }

    private void ReportGeometry()
    {
        var center = new Point(_desktopBounds.X + (_desktopBounds.Width / 2), _desktopBounds.Y + (_desktopBounds.Height / 2));
        var monitor = _monitors.FindMonitorAt(center);
        var geometry = _state.Geometry with
        {
            X = (int)Math.Round(_desktopBounds.X),
            Y = (int)Math.Round(_desktopBounds.Y),
            Width = (int)Math.Round(_desktopBounds.Width),
            Height = (int)Math.Round(_desktopBounds.Height),
            MonitorDeviceId = monitor?.DeviceName ?? _state.Geometry.MonitorDeviceId,
        };
        _state = _state with { Geometry = geometry };
        GeometryChanged?.Invoke(geometry);
    }
}
