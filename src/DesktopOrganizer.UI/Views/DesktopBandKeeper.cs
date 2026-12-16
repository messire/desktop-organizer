using System.Windows.Interop;
using System.Windows.Threading;
using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.UI.Views;

/// <summary>
/// Keeps a top-level window of this process in the desktop band (ADR-049) — the same two event-driven parts
/// <c>ChildWindow.ZOrder.cs</c> attaches to fence panels, for windows that are not <c>ChildWindow</c>s: a
/// <c>WM_WINDOWPOSCHANGING</c> filter that redirects any raise into the band before it happens, and a deferred
/// <see cref="IDesktopIntegrationService.KeepInDesktopBand"/> after every transition to visible. A window embedded
/// into <c>WorkerW</c> (mode E) is untouched — applicability is decided per call by the service from the fact
/// (<c>GA_ROOT</c>). No timer, no global hook; nothing is logged from the window procedure.
/// </summary>
internal sealed class DesktopBandKeeper
{
    private const int WmWindowPosChanging = 0x0046;

    private readonly Window _window;
    private readonly IDesktopIntegrationService _desktopIntegration;
    private HwndSource? _source;
    private HwndSourceHook? _hook;
    private bool _attached;

    /// <summary>
    /// Initializes a new instance of the <see cref="DesktopBandKeeper"/> class.
    /// </summary>
    /// <param name="window">The window to keep in the band.</param>
    /// <param name="desktopIntegration">The desktop integration service.</param>
    public DesktopBandKeeper(Window window, IDesktopIntegrationService desktopIntegration)
    {
        _window = window;
        _desktopIntegration = desktopIntegration;
    }

    /// <summary>Starts keeping the window in the band; call before the first <c>Show()</c>. Idempotent.</summary>
    public void Attach()
    {
        if (_attached)
        {
            return;
        }

        _attached = true;
        _window.SourceInitialized += OnSourceInitialized;
        _window.IsVisibleChanged += OnIsVisibleChanged;
        _window.Closed += OnClosed;
        InstallHook();
    }

    /// <summary>Puts the window back into the band right now (shell-restart recovery).</summary>
    public void Reassert()
    {
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            _desktopIntegration.KeepInDesktopBand(hwnd);
        }
        catch (Exception ex)
        {
            DesktopZOrderDiagnostics.Shared.WarnOnce("ZOrderReassertFailed", ex);
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e) => InstallHook();

    private void InstallHook()
    {
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd == IntPtr.Zero || _source is not null)
        {
            return;
        }

        try
        {
            var source = HwndSource.FromHwnd(hwnd);
            if (source is null)
            {
                return;
            }

            _hook = WindowProc;
            source.AddHook(_hook);
            _source = source;
        }
        catch (Exception ex)
        {
            _hook = null;
            DesktopZOrderDiagnostics.Shared.WarnOnce("ZOrderHookInstallFailed", ex);
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmWindowPosChanging)
        {
            return IntPtr.Zero;
        }

        try
        {
            _desktopIntegration.ConstrainWindowPosChangingToDesktopBand(hwnd, lParam);
        }
        catch (Exception ex)
        {
            DesktopZOrderDiagnostics.Shared.DeferWindowProcFailure(_window.Dispatcher, ex);
        }

        return IntPtr.Zero;
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            // Deferred: the native show has run by Loaded priority, so the real Z-order slot can be read.
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ReassertIfVisible));
        }
    }

    private void ReassertIfVisible()
    {
        if (_window.IsVisible)
        {
            Reassert();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _window.SourceInitialized -= OnSourceInitialized;
        _window.IsVisibleChanged -= OnIsVisibleChanged;
        _window.Closed -= OnClosed;
        var source = _source;
        var hook = _hook;
        _source = null;
        _hook = null;
        if (source is null || hook is null)
        {
            return;
        }

        try
        {
            source.RemoveHook(hook);
        }
        catch (Exception ex)
        {
            DesktopZOrderDiagnostics.Shared.WarnOnce("ZOrderHookRemoveFailed", ex);
        }
    }
}
