using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Rendering.Monitor;
using DesktopOrganizer.UI.State;

namespace DesktopOrganizer.UI.Services;

/// <summary>
/// Default <see cref="ISystemMonitorManager"/>. The persisted state lives on the pages
/// (<see cref="PageDescriptor.SystemMonitor"/> via <see cref="IPageManager.SetSystemMonitor"/>); this class turns it
/// into windows and leases:
/// <list type="bullet">
/// <item>only the active page's monitor is shown; every other page's window is hidden and its lease released, so the
/// sampling thread sleeps when no monitor is visible;</item>
/// <item>a page that disappears, or loses its monitor, has its window closed;</item>
/// <item>geometry reported by a window is stored on the page and saved through the debounced
/// <see cref="IApplicationStateService.RequestSave"/> (add/remove/settings use <see cref="IApplicationStateService.SaveNow"/>,
/// like every other structural page change).</item>
/// </list>
/// While nobody can see the desktop — the session is locked or the console / remote session is disconnected (see
/// <see cref="ISessionLockNotifier"/>), or the display is off (see <see cref="IDisplayPowerMonitor"/>) — every window is
/// suspended and every lease released, whatever the page; once all of those are over the active page's monitor is
/// presented and leased again.
/// </summary>
internal sealed class SystemMonitorManager : ISystemMonitorManager, IDisposable
{
    private readonly IPageManager _pages;
    private readonly IApplicationStateService _applicationState;
    private readonly ISystemMetricsService _metrics;
    private readonly Func<ISystemMonitorView> _viewFactory;
    private readonly ISessionLockNotifier? _sessionLock;
    private readonly IDisplayPowerMonitor? _displayPower;
    private readonly Dictionary<string, Entry> _entries = [];
    private bool _locked;
    private bool _displayOff;
    private bool _started;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMonitorManager"/> class.
    /// </summary>
    /// <param name="pages">Pages and their persisted monitor state.</param>
    /// <param name="applicationState">Persistence requests.</param>
    /// <param name="metrics">The shared metrics source whose leases this class holds.</param>
    /// <param name="viewFactory">Creates a NEW monitor window per call.</param>
    /// <param name="sessionLock">Session lock / disconnect source; <see langword="null"/> disables that pause.</param>
    /// <param name="displayPower">Display on/off source; <see langword="null"/> disables that pause.</param>
    public SystemMonitorManager(
        IPageManager pages,
        IApplicationStateService applicationState,
        ISystemMetricsService metrics,
        Func<ISystemMonitorView> viewFactory,
        ISessionLockNotifier? sessionLock = null,
        IDisplayPowerMonitor? displayPower = null)
    {
        _sessionLock = sessionLock;
        _displayPower = displayPower;
        _pages = pages;
        _applicationState = applicationState;
        _metrics = metrics;
        _viewFactory = viewFactory;
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public SystemMonitorState? Current => StateOf(_pages.CurrentPage);

    /// <inheritdoc />
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _pages.PageChanged += OnPageChanged;
        _pages.PagesChanged += OnPagesChanged;
        if (_sessionLock is not null)
        {
            _sessionLock.LockChanged += OnLockChanged;
        }

        if (_displayPower is not null)
        {
            _displayPower.DisplayOffChanged += OnDisplayOffChanged;
            _displayOff = _displayPower.IsDisplayOff;
        }

        Reconcile();
    }

    /// <inheritdoc />
    public void AddToCurrentPage()
    {
        var page = _pages.CurrentPage;
        if (StateOf(page) is not null || !_pages.SetSystemMonitor(page, new SystemMonitorState()))
        {
            return;
        }

        _applicationState.SaveNow();
        Reconcile();
    }

    /// <inheritdoc />
    public void RemoveFromCurrentPage()
    {
        if (!_pages.SetSystemMonitor(_pages.CurrentPage, null))
        {
            return;
        }

        _applicationState.SaveNow();
        Reconcile();
    }

    /// <inheritdoc />
    public void Update(Func<SystemMonitorState, SystemMonitorState> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var page = _pages.CurrentPage;
        if (StateOf(page) is not { } state || !_pages.SetSystemMonitor(page, change(state)))
        {
            return;
        }

        _applicationState.SaveNow();
        Reconcile();
    }

    /// <inheritdoc />
    public void ReassertAfterShellRestart()
    {
        if (_disposed)
        {
            return;
        }

        // Every window, not only the active page's: a hidden monitor on another page was embedded in the same WorkerW
        // and dies with it just the same. Dead views are dropped; Reconcile rebuilds the active page's one now and the
        // others lazily, when their page becomes active.
        var removedAny = false;
        foreach (var (page, entry) in _entries.ToList())
        {
            if (!entry.View.ReassertAfterShellRestart())
            {
                Remove(page);
                removedAny = true;
            }
        }

        if (removedAny)
        {
            Reconcile();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pages.PageChanged -= OnPageChanged;
        _pages.PagesChanged -= OnPagesChanged;
        if (_sessionLock is not null)
        {
            _sessionLock.LockChanged -= OnLockChanged;
        }

        if (_displayPower is not null)
        {
            _displayPower.DisplayOffChanged -= OnDisplayOffChanged;
        }

        foreach (var page in _entries.Keys.ToList())
        {
            try
            {
                Remove(page);
            }
            catch (InvalidOperationException)
            {
                // A window already closing while the application shuts down: nothing left to release.
            }
        }
    }

    /// <summary>Gets the number of pages whose monitor window currently exists (tests).</summary>
    internal int WindowCount => _entries.Count;

    /// <summary>Gets a value indicating whether nothing may be shown or sampled: locked / disconnected (the session notifier reports both) or display off.</summary>
    private bool IsPaused => _locked || _displayOff;

    /// <summary>Gets a value indicating whether the monitor of <paramref name="pageId"/> currently holds a metrics lease (tests).</summary>
    /// <param name="pageId">The page.</param>
    /// <returns><see langword="true"/> if a lease is held.</returns>
    internal bool HoldsLease(string pageId) => _entries.TryGetValue(pageId, out var entry) && entry.Lease is not null;

    private static void Suspend(Entry entry)
    {
        entry.View.Suspend();
        entry.Lease?.Dispose();
        entry.Lease = null;
    }

    private void OnPageChanged(string page) => Reconcile();

    private void OnPagesChanged() => Reconcile();

    private void OnLockChanged(bool locked)
    {
        if (_locked == locked)
        {
            return;
        }

        _locked = locked;
        Reconcile();
    }

    private void OnDisplayOffChanged(bool off)
    {
        if (_displayOff == off)
        {
            return;
        }

        _displayOff = off;
        Reconcile();
    }

    private SystemMonitorState? StateOf(string pageId)
        => _pages.PageDescriptors.FirstOrDefault(p => p.Id == pageId)?.SystemMonitor;

    /// <summary>Brings windows and leases in line with the pages: current page shown and leased, the rest hidden and released, orphans closed.</summary>
    private void Reconcile()
    {
        if (_disposed)
        {
            return;
        }

        var current = _pages.CurrentPage;
        var paused = IsPaused;
        foreach (var page in _entries.Keys.ToList())
        {
            if (StateOf(page) is null)
            {
                Remove(page);
            }
            else if (paused || page != current)
            {
                Suspend(_entries[page]);
            }
        }

        if (!paused && StateOf(current) is { } state)
        {
            Present(current, state);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Present(string page, SystemMonitorState state)
    {
        if (!_entries.TryGetValue(page, out var entry))
        {
            var view = _viewFactory();
            entry = new Entry(view, state);
            view.GeometryChanged += (widget, geometry) => OnGeometryChanged(page, widget, geometry);
            view.Initialize(state);
            _entries[page] = entry;
        }
        else if (entry.State.WanIp != state.WanIp
            || entry.State.Appearance != state.Appearance
            || !entry.State.Blocks.SequenceEqual(state.Blocks))
        {
            entry.View.UpdateConfiguration(state);
        }

        var demand = SystemMonitorBlockNames.DemandFor(state.Blocks, state.WanIp);
        if (entry.Lease is null || entry.Demand != demand || entry.PingHost != state.PingHost)
        {
            // Take the new lease before dropping the old one so a sampler both need keeps running.
            var lease = demand == SystemMetricsDemand.None ? null : _metrics.Acquire(demand, state.PingHost);
            entry.Lease?.Dispose();
            entry.Lease = lease;
            entry.Demand = demand;
            entry.PingHost = state.PingHost;
        }

        // UpdateConfiguration may have reported reflowed geometry into the page state; keep that, not the stale copy.
        entry.State = StateOf(page) ?? state;
        entry.View.Present();
    }

    private void OnGeometryChanged(string page, string? widget, SystemMonitorGeometry geometry)
    {
        if (StateOf(page) is not { } state)
        {
            return;
        }

        var updated = widget is null
            ? state with { Geometry = geometry }
            : state with { Widgets = new Dictionary<string, SystemMonitorGeometry>(state.Widgets, StringComparer.Ordinal) { [widget] = geometry } };
        _pages.SetSystemMonitor(page, updated);
        if (_entries.TryGetValue(page, out var entry))
        {
            entry.State = updated;
        }

        _applicationState.RequestSave();
    }

    private void Remove(string page)
    {
        if (!_entries.Remove(page, out var entry))
        {
            return;
        }

        entry.Lease?.Dispose();
        entry.View.Close();
    }

    private sealed class Entry(ISystemMonitorView view, SystemMonitorState state)
    {
        public ISystemMonitorView View { get; } = view;

        public SystemMonitorState State { get; set; } = state;

        public IDisposable? Lease { get; set; }

        public SystemMetricsDemand Demand { get; set; }

        public string PingHost { get; set; } = string.Empty;
    }
}
