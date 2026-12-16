using System.Globalization;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.UI.Interaction;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Rendering.Monitor;
using DesktopOrganizer.UI.Services;
using DesktopOrganizer.UI.Theming;

namespace DesktopOrganizer.UI.Views;

/// <summary>
/// The system monitor window (ADR-007's "own window type" pattern, not a <c>ChildWindow</c>): a layered, tool-window,
/// no-activate top-level window that is embedded into the desktop layer exactly as fence panels are —
/// <c>EmbedInDesktop</c> (which applies <c>WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE</c>), the desktop-band keeper of ADR-049
/// for the top-level layout of Windows 11 24H2+, and the per-monitor desktop-DIP geometry adapter of ADR-037. It is
/// moved by dragging anywhere on the strip and resized by the corner grip; both are blocked while the layout is
/// locked. Geometry is reported to the manager only when a gesture ends.
/// </summary>
public partial class SystemMonitorWindow : Window
{
    private const double DragThreshold = 4;

    private readonly IDesktopIntegrationService _desktopIntegration;
    private readonly IDesktopScaleProvider _desktopScale;
    private readonly IMonitorService _monitors;
    private readonly ISystemMetricsService _metrics;
    private readonly ILocalizationService _localization;
    private readonly ILayoutEditModeService _layoutEditMode;
    private readonly IAppSettings _appSettings;
    private readonly IConfirmationService _confirmation;
    private readonly Action _openSettings;
    private readonly Action _removeMonitor;
    private readonly DesktopBandKeeper _bandKeeper;

    // The other widgets' cards and the panels, taken once when a gesture starts (nothing else moves while the mouse is captured).
    private readonly List<Rect> _gestureObstacles = [];

    private SystemMonitorState _state = new();
    private Rect _desktopBounds;
    private bool _running;
    private bool _cleanedUp;

    // The HWND this window was created with, captured on SourceInitialized (same pattern as
    // ChildWindow.ShellRecovery): after an Explorer restart WPF may already report IntPtr.Zero, or keep the stale
    // value, for a window the dying WorkerW took with it; the captured value is what IsWindow must be asked about.
    private IntPtr _trackedHwnd;
    private bool _externallyDestroyed;

    private bool _dragging;
    private bool _dragStarted;
    private bool _resizing;
    private Point _dragStartScreenCursor;
    private Point _dragStartTopLeftPx;
    private Rect _gestureOrigin;
    private Rect _gestureCard;
    private FrameworkElement? _resizeHandle;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMonitorWindow"/> class.
    /// </summary>
    /// <param name="desktopIntegration">Embeds the window in the desktop layer and keeps it in the desktop band.</param>
    /// <param name="desktopScale">Per-monitor DPI snapshot provider (ADR-037).</param>
    /// <param name="monitors">Monitor topology for placement and re-clamping.</param>
    /// <param name="metrics">The shared metrics source the surface polls.</param>
    /// <param name="localization">Source of the surface's labels.</param>
    /// <param name="layoutEditMode">Layout lock and edit mode: with the normal-mode preference they decide whether moving and resizing are allowed.</param>
    /// <param name="appSettings">Source of the normal-mode gesture preference.</param>
    /// <param name="confirmation">Asks before the monitor is removed from the context menu.</param>
    /// <param name="openSettings">Opens the settings window at the System monitor section.</param>
    /// <param name="removeMonitor">Removes this page's monitor (the manager closes the window).</param>
    internal SystemMonitorWindow(
        IDesktopIntegrationService desktopIntegration,
        IDesktopScaleProvider desktopScale,
        IMonitorService monitors,
        ISystemMetricsService metrics,
        ILocalizationService localization,
        ILayoutEditModeService layoutEditMode,
        IAppSettings appSettings,
        IConfirmationService confirmation,
        Action openSettings,
        Action removeMonitor)
    {
        _desktopIntegration = desktopIntegration;
        _desktopScale = desktopScale;
        _monitors = monitors;
        _metrics = metrics;
        _localization = localization;
        _layoutEditMode = layoutEditMode;
        _appSettings = appSettings;
        _confirmation = confirmation;
        _openSettings = openSettings;
        _removeMonitor = removeMonitor;
        InitializeComponent();

        _bandKeeper = new DesktopBandKeeper(this, desktopIntegration);
        _bandKeeper.Attach();

        Surface.PaletteChanged += ApplyFrameColors;
        Surface.SizeChanged += (_, _) => UpdateFrameMargin();
        Surface.MouseLeftButtonDown += OnSurfaceMouseDown;
        Surface.MouseMove += OnSurfaceMouseMove;
        Surface.MouseLeftButtonUp += OnSurfaceMouseUp;
        Surface.LostMouseCapture += OnLostCapture;
        foreach (var handle in ResizeHandles())
        {
            handle.MouseLeftButtonDown += OnGripMouseDown;
            handle.MouseMove += OnGripMouseMove;
            handle.MouseLeftButtonUp += OnGripMouseUp;
            handle.LostMouseCapture += OnLostCapture;
        }

        _monitors.MonitorsChanged += OnMonitorsChanged;
        _localization.CultureChanged += OnCultureChanged;
        _layoutEditMode.PropertyChanged += OnLayoutPolicyChanged;
        _layoutEditMode.ModeChanged += OnLayoutModeChanged;
        ApplyGesturePolicy();
    }

    /// <summary>Raised (UI thread) when the user finished moving or resizing the window, and when it had to be moved back onto a monitor.</summary>
    public event Action<SystemMonitorGeometry>? GeometryChanged;

    /// <summary>
    /// Gets or sets the widget this window shows (<see cref="SystemMonitorLayout.BuildWidgets"/>), or <see langword="null"/> for
    /// the whole strip. Set before <see cref="Initialize"/>; the geometry in the state passed in is this widget's.
    /// </summary>
    internal string? WidgetKey { get; set; }

    /// <summary>
    /// Gets or sets what this widget must keep its distance from while it is dragged: fills the list with the other widgets'
    /// cards and the panels, in desktop DIP. Set by the widget group; <see langword="null"/> means no neighbours.
    /// </summary>
    internal Action<SystemMonitorWindow, List<Rect>>? CollectObstacles { get; set; }

    /// <summary>Gets the visible card in desktop DIP: the window without its transparent widget margin.</summary>
    internal Rect CardBounds
    {
        get
        {
            var inset = CardInset();
            return new Rect(
                _desktopBounds.X + inset,
                _desktopBounds.Y + inset,
                Math.Max(0, _desktopBounds.Width - (2 * inset)),
                Math.Max(0, _desktopBounds.Height - (2 * inset)));
        }
    }

    /// <summary>Applies the state for the first time: blocks, WAN line, placement (<see cref="SystemMonitorState.Geometry"/>). Does not show the window.</summary>
    /// <param name="state">The monitor state, its geometry being this window's.</param>
    public void Initialize(SystemMonitorState state)
    {
        _state = state;
        ApplyConfiguration(state);
        _desktopBounds = SystemMonitorPlacement.Resolve(state.Geometry, Surface.DesignSize, _monitors);
        PanelWindowCoordinates.WriteDesktopBounds(this, _desktopBounds, _desktopScale.Current);
    }

    /// <summary>Applies changed blocks / WAN setting / appearance; geometry is left as the user placed it.</summary>
    /// <param name="state">The monitor state.</param>
    public void UpdateConfiguration(SystemMonitorState state)
    {
        // Reflow: a block toggle changes the design size; keep the user's scale per axis and re-clamp into the monitor.
        var oldDesign = Surface.DesignSize;
        _state = state with { Geometry = _state.Geometry };
        ApplyConfiguration(state);
        if (_dragging || _resizing)
        {
            return;
        }

        var work = SystemMonitorPlacement.WorkAreaFor(_desktopBounds, _monitors);
        var reflowed = SystemMonitorPlacement.Reflow(_desktopBounds, oldDesign, Surface.DesignSize, work);
        if (!NearlyEqual(reflowed, _desktopBounds))
        {
            _desktopBounds = reflowed;
            PanelWindowCoordinates.WriteDesktopBounds(this, reflowed, _desktopScale.Current);
            ReportGeometry();
        }
    }

    /// <summary>Shows the window and starts its refresh.</summary>
    public void Present()
    {
        Show();
        if (!_running)
        {
            _running = true;
            Surface.Start(_metrics);
        }
    }

    /// <summary>Hides the window and stops its refresh.</summary>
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

    /// <summary>Re-asserts the desktop layer after an Explorer restart.</summary>
    /// <returns><see langword="false"/> when the native window did not survive and must be rebuilt.</returns>
    public bool ReassertAfterShellRestart()
    {
        var current = new WindowInteropHelper(this).Handle;
        var hwnd = _trackedHwnd != IntPtr.Zero ? _trackedHwnd : current;
        if (hwnd == IntPtr.Zero)
        {
            // Never had a native window: nothing to re-assert, nothing lost.
            return true;
        }

        if (_externallyDestroyed || current != hwnd || !_desktopIntegration.IsWindowAlive(hwnd))
        {
            // The WorkerW parent died with Explorer, and the window with it (WPF may not have seen a close):
            // release what the close path would have and let the manager rebuild the view.
            _externallyDestroyed = true;
            CleanUp();
            return false;
        }

        _desktopIntegration.EmbedInDesktop(hwnd);
        _desktopScale.ReportPanelWindow(hwnd);
        _bandKeeper.Reassert();
        return true;
    }

    /// <summary>
    /// Closes the window for good. Safe on a window whose HWND was destroyed from outside (Explorer restart): the
    /// clean-up runs first and never depends on the native window, and WPF's close path is only attempted when the
    /// window is still alive; a dead window's managed shell is left to the GC.
    /// </summary>
    internal void CloseView()
    {
        CleanUp();
        if (_externallyDestroyed || !IsNativeWindowAlive())
        {
            return;
        }

        try
        {
            Close();
        }
        catch (InvalidOperationException)
        {
            // Already closing / closed (e.g. during application shutdown): the clean-up above already ran.
        }
    }

    /// <inheritdoc />
    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        UpdateGripVisibility();
    }

    /// <inheritdoc />
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        UpdateGripVisibility();
    }

    /// <inheritdoc />
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        _trackedHwnd = hwnd;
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

    private static bool NearlyEqual(Rect a, Rect b)
        => Math.Abs(a.X - b.X) < 0.5 && Math.Abs(a.Y - b.Y) < 0.5 && Math.Abs(a.Width - b.Width) < 0.5 && Math.Abs(a.Height - b.Height) < 0.5;

    private void ApplyConfiguration(SystemMonitorState state)
    {
        Surface.Configure(state.Blocks, state.WanIp, WidgetKey);
        Surface.SetAppearance(state.Appearance);
        Surface.SetLabels(SystemMonitorLabels.FromLocalization(_localization), _localization.CurrentCulture);
        UpdateFrameMargin();
    }

    private void ApplyFrameColors(SystemMonitorPalette palette)
    {
        PanelTheme.SetAccent(Frame, palette.FrameAccent);
        PanelTheme.SetText(Frame, palette.Primary);
        Frame.AccentBrush = palette.FrameAccent;
        Frame.SurfaceBrush = palette.Card;
    }

    // The card's margin in design units, and in desktop DIP at the current bounds.
    private double CardMargin() => WidgetKey is null ? 0 : SystemMonitorLayout.WidgetMargin;

    private double CardInset() => CardMargin() * Surface.ScaleFor(_desktopBounds.Size);

    private FrameworkElement[] ResizeHandles() => [ResizeRight, ResizeBottom, ResizeGrip];

    private void UpdateFrameMargin()
    {
        // The card starts one scaled widget margin inside the window; the chrome insets its own surface itself.
        var card = SystemMonitorLayout.WidgetMargin * Surface.ScaleFor(Surface.RenderSize);
        Frame.Margin = new Thickness(Math.Max(0, card - PanelMetrics.ChromeOuterInset));
        foreach (var handle in ResizeHandles())
        {
            handle.Margin = new Thickness(0, 0, card, card);
        }
    }

    private void UpdateFrameState()
    {
        Frame.VisualState = InteractionVisualState.Resolve(
            _resizing ? PanelInteractionState.Resizing : _dragStarted ? PanelInteractionState.Dragging : PanelInteractionState.Idle,
            IsMouseOver,
            isTitleEditing: false);
        Frame.IsLayoutEditing = _layoutEditMode.IsEditing;
    }

    private bool IsNativeWindowAlive()
    {
        if (_trackedHwnd == IntPtr.Zero)
        {
            // Never shown: WPF's Close is a plain managed close.
            return true;
        }

        return new WindowInteropHelper(this).Handle == _trackedHwnd && _desktopIntegration.IsWindowAlive(_trackedHwnd);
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
        _layoutEditMode.PropertyChanged -= OnLayoutPolicyChanged;
        _layoutEditMode.ModeChanged -= OnLayoutModeChanged;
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

    private void MonitorMenu_Opened(object sender, RoutedEventArgs e)
        => LockMenuItem.IsChecked = _layoutEditMode.IsLayoutLocked;

    private void SettingsMenu_Click(object sender, RoutedEventArgs e) => _openSettings();

    private void LockMenu_Click(object sender, RoutedEventArgs e)
        => _layoutEditMode.IsLayoutLocked = LockMenuItem.IsChecked;

    private void RemoveMenu_Click(object sender, RoutedEventArgs e)
        => Dispatcher.BeginInvoke(new Action(() =>
        {
            // Deferred out of the menu's own click handling: removing closes this very window.
            if (_cleanedUp)
            {
                return;
            }

            if (_confirmation.Confirm(
                    _localization.GetString("SystemMonitor_Confirm_Remove_Message"),
                    _localization.GetString("SystemMonitor_Confirm_Remove_Title"),
                    MessageBoxImage.Warning))
            {
                _removeMonitor();
            }
        }));

    private LayoutGestureAllowance Gestures() => LayoutGesturePolicy.Resolve(
        _layoutEditMode.Mode,
        _layoutEditMode.IsLayoutLocked,
        NormalModeLayoutGesturesParser.ParseOrMoveOnly(_appSettings.NormalModeLayoutGestures));

    private void OnLayoutPolicyChanged(object? sender, EventArgs e) => OnLayoutPolicyChangedCore();

    private void OnLayoutModeChanged(object? sender, LayoutModeChangedEventArgs e) => OnLayoutPolicyChangedCore();

    private void OnLayoutPolicyChangedCore()
    {
        if (Dispatcher.CheckAccess())
        {
            ApplyGesturePolicy();
        }
        else
        {
            Dispatcher.BeginInvoke(new Action(ApplyGesturePolicy));
        }
    }

    private void ApplyGesturePolicy()
    {
        if (_cleanedUp)
        {
            return;
        }

        var allowance = Gestures();
        if ((_dragging && !allowance.CanMove) || (_resizing && !allowance.CanResize))
        {
            // The policy turned the gesture off mid-flight: keep what the user has so far and stop.
            CommitGesture();
            Surface.ReleaseMouseCapture();
            _resizeHandle?.ReleaseMouseCapture();
        }

        UpdateGripVisibility();
    }

    private void UpdateGripVisibility()
    {
        var show = Gestures().CanResize
            && (IsMouseOver || _resizing || _layoutEditMode.Mode == LayoutInteractionMode.EditLayout);
        foreach (var handle in ResizeHandles())
        {
            handle.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        UpdateFrameState();
    }

    private void OnSurfaceMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || !Gestures().CanMove)
        {
            return;
        }

        _dragging = true;
        _dragStarted = false;
        AnchorGesture(e);
        Surface.CaptureMouse();
        e.Handled = true;
    }

    private void AnchorGesture(MouseEventArgs e)
    {
        // Physical screen-pixel anchors, as PanelDragMoveBehavior does: a DIP delta read via GetPosition(this)
        // changes scale when the window crosses onto a monitor with another DPI and would make it jump.
        _dragStartScreenCursor = PointToScreen(e.GetPosition(this));
        _dragStartTopLeftPx = PointToScreen(new Point(0, 0));
        _gestureOrigin = _desktopBounds;
    }

    private void OnSurfaceMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        var currentScreenCursor = PointToScreen(e.GetPosition(this));
        var delta = currentScreenCursor - _dragStartScreenCursor;
        if (!_dragStarted)
        {
            if (Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y)) < DragThreshold)
            {
                return;
            }

            _dragStarted = true;
            _gestureObstacles.Clear();
            CollectObstacles?.Invoke(this, _gestureObstacles);
            UpdateFrameState();
        }

        var topLeft = DragPositionCalculator.ResolveDesktopTopLeft(
            _dragStartTopLeftPx, _dragStartScreenCursor, currentScreenCursor, _desktopScale.Current);

        // Snap the visible card, not the window: its transparent margin must not count towards the gap.
        var inset = CardInset();
        var card = CardBounds;
        var cardTopLeft = SystemMonitorSnap.Resolve(
            card,
            new Point(topLeft.X + inset, topLeft.Y + inset),
            _gestureObstacles,
            _appSettings.GridSize,
            _appSettings.GridSnapDistance,
            _appSettings.MonitorWidgetGap,
            freeMove: (Keyboard.Modifiers & ModifierKeys.Alt) != 0);
        var proposed = new Rect(new Point(cardTopLeft.X - inset, cardTopLeft.Y - inset), _gestureOrigin.Size);
        _desktopBounds = SystemMonitorPlacement.ClampMove(proposed, _monitors);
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
        if (e.ChangedButton != MouseButton.Left || !Gestures().CanResize || sender is not FrameworkElement handle)
        {
            return;
        }

        _resizing = true;
        _resizeHandle = handle;
        AnchorGesture(e);
        _gestureCard = CardBounds;
        _gestureObstacles.Clear();
        CollectObstacles?.Invoke(this, _gestureObstacles);
        handle.CaptureMouse();
        UpdateFrameState();
        e.Handled = true;
    }

    private void OnGripMouseMove(object sender, MouseEventArgs e)
    {
        if (!_resizing)
        {
            return;
        }

        var scale = _desktopScale.Current;
        var cursor = PointToScreen(e.GetPosition(this));
        var delta = DragPositionCalculator.ResolveDesktopTopLeft(_dragStartTopLeftPx, _dragStartScreenCursor, cursor, scale)
            - DragPositionCalculator.ResolveDesktopTopLeft(_dragStartTopLeftPx, _dragStartScreenCursor, _dragStartScreenCursor, scale);
        ResizeCard(new Vector(
            ReferenceEquals(_resizeHandle, ResizeBottom) ? 0 : delta.X,
            ReferenceEquals(_resizeHandle, ResizeRight) ? 0 : delta.Y));
    }

    private void ResizeCard(Vector delta)
    {
        var margin = CardMargin();
        var design = Surface.DesignSize;
        var cardDesign = new Size(Math.Max(1, design.Width - (2 * margin)), Math.Max(1, design.Height - (2 * margin)));
        var card = SystemMonitorResize.Resolve(
            _gestureCard,
            delta,
            _appSettings.MonitorWidgetGap,
            new Size(cardDesign.Width * SystemMonitorPlacement.MinScale, cardDesign.Height * SystemMonitorPlacement.MinScale),
            _gestureObstacles,
            SystemMonitorPlacement.WorkAreaFor(_gestureOrigin, _monitors));

        var resized = card.Size == _gestureCard.Size ? _gestureOrigin : SystemMonitorPlacement.WindowForCard(card, design, margin);
        if (!NearlyEqual(resized, _desktopBounds))
        {
            _desktopBounds = resized;
            PanelWindowCoordinates.WriteDesktopBounds(this, resized, _desktopScale.Current);
        }
    }

    private void OnGripMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_resizing)
        {
            FinishGesture((UIElement)sender);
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
        var committed = PanelWindowCoordinates.ReadDesktopBounds(this, _desktopScale.Current);
        var changed = !NearlyEqual(committed, _gestureOrigin);
        _desktopBounds = changed ? committed : _gestureOrigin;
        UpdateGripVisibility();

        // A plain click (or a drag that ended where it began) writes no state.
        if (changed)
        {
            ReportGeometry();
        }
    }

    private void EndGestures()
    {
        _dragging = false;
        _dragStarted = false;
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
