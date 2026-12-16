using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Tests.Fakes;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Services;
using DesktopOrganizer.UI.State;
using Moq;

namespace DesktopOrganizer.Tests.Unit.Services;

/// <summary>
/// <see cref="SystemMonitorManager"/>: the metrics lease is held only while a monitor is visible (active page), at most
/// one window per page, and a deleted page's monitor is closed — with a fake metrics service and fake windows.
/// </summary>
[Trait(UnitTests, "DesktopOrganizer.UI")]
public class SystemMonitorManagerTests
{
    private readonly FakePageManager _pages = new();
    private readonly FakeSystemMetricsLeases _metrics = new();
    private readonly FakeSessionLockNotifier _lock = new();
    private readonly FakeDisplayPowerMonitor _display = new();
    private readonly Mock<IApplicationStateService> _state = new();
    private readonly List<FakeSystemMonitorView> _views = [];

    /// <summary>A page that already has a monitor on startup gets one window, shown, and one lease for the blocks' sections.</summary>
    [Fact]
    public void Start_ActivePageWithMonitor_ShowsWindowAndAcquiresLease()
    {
        _pages.Seed("default", new SystemMonitorState { PingHost = "example.org" });

        using var manager = CreateStarted();

        var view = Assert.Single(_views);
        Assert.True(view.IsShown);
        Assert.Equal(1, view.InitializeCount);
        Assert.Equal(1, _metrics.ActiveLeases);
        Assert.Equal("example.org", _metrics.LastPingHost);
        var demand = _metrics.ActiveDemands[0];
        Assert.True(demand.HasFlag(SystemMetricsDemand.Cpu | SystemMetricsDemand.Disk | SystemMetricsDemand.Net | SystemMetricsDemand.Processes | SystemMetricsDemand.Gpu | SystemMetricsDemand.LanIp | SystemMetricsDemand.Ping));
        Assert.False(demand.HasFlag(SystemMetricsDemand.WanIp));
    }

    /// <summary>No monitor on the active page: no window, no lease.</summary>
    [Fact]
    public void Start_ActivePageWithoutMonitor_CreatesNothing()
    {
        using var manager = CreateStarted();

        Assert.Empty(_views);
        Assert.Equal(0, _metrics.AcquireCount);
    }

    /// <summary>Switching away hides the window and releases the lease; switching back reuses the window and takes a new lease.</summary>
    [Fact]
    public void PageSwitch_ReleasesLeaseThenReacquiresOnReturn()
    {
        _pages.Seed("default", new SystemMonitorState());
        _pages.Add("other");
        using var manager = CreateStarted();
        var view = Assert.Single(_views);

        _pages.SwitchTo("other");

        Assert.False(view.IsShown);
        Assert.Equal(1, view.SuspendCount);
        Assert.Equal(0, _metrics.ActiveLeases);
        Assert.False(view.IsClosed);

        _pages.SwitchTo("default");

        Assert.True(view.IsShown);
        Assert.Single(_views);
        Assert.Equal(1, _metrics.ActiveLeases);
        Assert.Equal(2, _metrics.AcquireCount);
    }

    /// <summary>Two pages with a monitor each: only the active page's window is shown and leased at any time.</summary>
    [Fact]
    public void TwoMonitors_OnlyActivePageHoldsALease()
    {
        _pages.Seed("default", new SystemMonitorState());
        _pages.Add("p2", new SystemMonitorState());
        using var manager = CreateStarted();

        Assert.Equal(1, _metrics.ActiveLeases);
        Assert.Single(_views, v => v.IsShown);

        _pages.SwitchTo("p2");

        Assert.Equal(2, _views.Count);
        Assert.Equal(1, _metrics.ActiveLeases);
        Assert.Single(_views, v => v.IsShown);
        Assert.True(manager.HoldsLease("p2"));
        Assert.False(manager.HoldsLease("default"));
    }

    /// <summary>Deleting a page closes its monitor window and releases its lease.</summary>
    [Fact]
    public void PageDelete_ClosesMonitorAndReleasesLease()
    {
        _pages.Add("doomed", new SystemMonitorState());
        using var manager = CreateStarted();
        _pages.SwitchTo("doomed");
        var view = Assert.Single(_views);
        Assert.Equal(1, _metrics.ActiveLeases);

        _pages.RemovePage("doomed");

        Assert.True(view.IsClosed);
        Assert.Equal(0, _metrics.ActiveLeases);
        Assert.Equal(0, manager.WindowCount);
    }

    /// <summary>Deleting a page other than the active one closes that page's hidden window too.</summary>
    [Fact]
    public void PageDelete_OfInactivePage_ClosesItsHiddenWindow()
    {
        _pages.Seed("default", new SystemMonitorState());
        _pages.Add("p2", new SystemMonitorState());
        using var manager = CreateStarted();
        _pages.SwitchTo("p2");
        _pages.SwitchTo("default");
        var hidden = _views.Single(v => !v.IsShown);

        _pages.RemovePage("p2");

        Assert.True(hidden.IsClosed);
        Assert.Equal(1, manager.WindowCount);
    }

    /// <summary>"Add system monitor" creates the window and lease on the current page and saves immediately.</summary>
    [Fact]
    public void AddToCurrentPage_CreatesWindowLeaseAndSaves()
    {
        using var manager = CreateStarted();

        manager.AddToCurrentPage();

        Assert.NotNull(manager.Current);
        Assert.Single(_views, v => v.IsShown);
        Assert.Equal(1, _metrics.ActiveLeases);
        _state.Verify(s => s.SaveNow(), Times.Once);

        manager.AddToCurrentPage();

        Assert.Single(_views);
        _state.Verify(s => s.SaveNow(), Times.Once);
    }

    /// <summary>"Remove system monitor" closes the window, releases the lease, clears the page state and saves.</summary>
    [Fact]
    public void RemoveFromCurrentPage_ClosesWindowAndClearsState()
    {
        _pages.Seed("default", new SystemMonitorState());
        using var manager = CreateStarted();
        var view = Assert.Single(_views);

        manager.RemoveFromCurrentPage();

        Assert.True(view.IsClosed);
        Assert.Equal(0, _metrics.ActiveLeases);
        Assert.Null(manager.Current);
        Assert.Null(_pages.PageDescriptors.Single().SystemMonitor);
        _state.Verify(s => s.SaveNow(), Times.Once);
    }

    /// <summary>Changing the blocks re-applies them to the live window and swaps the lease for the new demand.</summary>
    [Fact]
    public void Update_BlocksChange_ReconfiguresWindowAndSwapsLease()
    {
        _pages.Seed("default", new SystemMonitorState { Blocks = ["clock", "cpu"] });
        using var manager = CreateStarted();
        var view = Assert.Single(_views);
        Assert.Equal(SystemMetricsDemand.Cpu, _metrics.ActiveDemands.Single());

        manager.Update(s => s with { Blocks = ["clock", "cpu", "net"], WanIp = false });

        Assert.Equal(new[] { "clock", "cpu", "net" }, view.LastConfiguration!.Blocks);
        Assert.Equal(1, _metrics.ActiveLeases);
        Assert.Equal(SystemMetricsDemand.Cpu | SystemMetricsDemand.Net, _metrics.ActiveDemands.Single());
        Assert.Single(_views);
    }

    /// <summary>A monitor whose blocks need no metrics (clock, map) holds no lease at all.</summary>
    [Fact]
    public void ClockOnlyMonitor_HoldsNoLease()
    {
        _pages.Seed("default", new SystemMonitorState { Blocks = ["clock", "map", "unknownBlock"] });

        using var manager = CreateStarted();

        Assert.Single(_views, v => v.IsShown);
        Assert.Equal(0, _metrics.AcquireCount);
    }

    /// <summary>Enabling the WAN lookup adds the WanIp section to the lease.</summary>
    [Fact]
    public void Update_WanIpOn_AddsWanDemand()
    {
        _pages.Seed("default", new SystemMonitorState { Blocks = ["ip"] });
        using var manager = CreateStarted();
        Assert.Equal(SystemMetricsDemand.LanIp, _metrics.ActiveDemands.Single());

        manager.Update(s => s with { WanIp = true });

        Assert.Equal(SystemMetricsDemand.LanIp | SystemMetricsDemand.WanIp, _metrics.ActiveDemands.Single());
    }

    /// <summary>A finished move/resize is stored on the page and saved through the debounced path only.</summary>
    [Fact]
    public void GeometryChanged_StoresOnPageAndRequestsDebouncedSave()
    {
        _pages.Seed("default", new SystemMonitorState());
        using var manager = CreateStarted();
        var view = Assert.Single(_views);

        view.RaiseGeometryChanged(new SystemMonitorGeometry { X = 10, Y = 20, Width = 900, Height = 200 });

        var geometry = _pages.PageDescriptors.Single().SystemMonitor!.Geometry;
        Assert.Equal((10, 20, 900, 200), (geometry.X, geometry.Y, geometry.Width, geometry.Height));
        _state.Verify(s => s.RequestSave(), Times.Once);
        _state.Verify(s => s.SaveNow(), Times.Never);
        Assert.Equal(1, _metrics.AcquireCount);
        Assert.Null(view.LastConfiguration);
    }

    /// <summary>A window that died with Explorer is rebuilt (new window, fresh lease); a surviving one is kept.</summary>
    [Fact]
    public void ReassertAfterShellRestart_RebuildsDeadWindowOnly()
    {
        _pages.Seed("default", new SystemMonitorState());
        using var manager = CreateStarted();

        manager.ReassertAfterShellRestart();
        Assert.Single(_views);

        _views[0].Survives = false;
        manager.ReassertAfterShellRestart();

        Assert.Equal(2, _views.Count);
        Assert.True(_views[0].IsClosed);
        Assert.True(_views[1].IsShown);
        Assert.Equal(1, _metrics.ActiveLeases);
    }

    /// <summary>
    /// A hidden monitor on another page that died with Explorer is dropped too (not only the active page's); it is not
    /// rebuilt until its page becomes active again, and then exactly once.
    /// </summary>
    [Fact]
    public void ReassertAfterShellRestart_DeadHiddenViewOnOtherPage_IsDroppedAndRebuiltLazily()
    {
        _pages.Seed("default", new SystemMonitorState());
        _pages.Add("p2", new SystemMonitorState());
        using var manager = CreateStarted();
        _pages.SwitchTo("p2");
        _pages.SwitchTo("default");
        Assert.Equal(2, _views.Count);
        var hidden = _views[1];
        Assert.False(hidden.IsShown);

        hidden.Survives = false;
        manager.ReassertAfterShellRestart();

        Assert.True(hidden.IsClosed);
        Assert.Equal(1, manager.WindowCount);
        Assert.Equal(2, _views.Count);
        Assert.True(_views[0].IsShown);
        Assert.Equal(1, _metrics.ActiveLeases);

        _pages.SwitchTo("p2");

        Assert.Equal(3, _views.Count);
        Assert.True(_views[2].IsShown);
        Assert.True(manager.HoldsLease("p2"));
        Assert.Equal(1, _metrics.ActiveLeases);
    }

    /// <summary>Disposing the manager closes every window and releases every lease.</summary>
    [Fact]
    public void Dispose_ClosesWindowsAndReleasesLeases()
    {
        _pages.Seed("default", new SystemMonitorState());
        _pages.Add("p2", new SystemMonitorState());
        var manager = CreateStarted();
        _pages.SwitchTo("p2");

        manager.Dispose();

        Assert.All(_views, v => Assert.True(v.IsClosed));
        Assert.Equal(0, _metrics.ActiveLeases);
    }

    /// <summary>Locking the session suspends the window and releases the lease; unlocking presents it and leases again.</summary>
    [Fact]
    public void SessionLock_ReleasesLease_UnlockReacquires()
    {
        _pages.Seed("default", new SystemMonitorState());
        using var manager = CreateStarted();
        var view = Assert.Single(_views);

        _lock.Raise(true);

        Assert.Equal(0, _metrics.ActiveLeases);
        Assert.False(view.IsShown);
        Assert.Equal(1, view.SuspendCount);
        Assert.False(manager.HoldsLease("default"));
        Assert.False(view.IsClosed);

        _lock.Raise(false);

        Assert.Single(_views);
        Assert.True(view.IsShown);
        Assert.Equal(1, _metrics.ActiveLeases);
        Assert.Equal(2, _metrics.AcquireCount);
    }

    /// <summary>After unlock only the active page's monitor is leased again; the other page stays suspended.</summary>
    [Fact]
    public void SessionUnlock_ReacquiresOnlyActivePageMonitor()
    {
        _pages.Seed("default", new SystemMonitorState());
        _pages.Add("p2", new SystemMonitorState());
        using var manager = CreateStarted();
        _pages.SwitchTo("p2");

        _lock.Raise(true);
        Assert.Equal(0, _metrics.ActiveLeases);
        _lock.Raise(false);

        Assert.Equal(1, _metrics.ActiveLeases);
        Assert.True(manager.HoldsLease("p2"));
        Assert.False(manager.HoldsLease("default"));
        Assert.True(_views[1].IsShown);
        Assert.False(_views[0].IsShown);
    }

    /// <summary>A page switch while locked leases nothing; repeated lock notifications do nothing more.</summary>
    [Fact]
    public void SessionLock_PageSwitchWhileLocked_DoesNotLease()
    {
        _pages.Seed("default", new SystemMonitorState());
        _pages.Add("p2", new SystemMonitorState());
        using var manager = CreateStarted();

        _lock.Raise(true);
        _lock.Raise(true);
        _pages.SwitchTo("p2");

        Assert.Equal(0, _metrics.ActiveLeases);
        Assert.All(_views, v => Assert.False(v.IsShown));
        Assert.Single(_views);
    }

    /// <summary>The display turning off suspends the monitor and releases the lease while the session stays unlocked; on again resumes.</summary>
    [Fact]
    public void DisplayOff_ReleasesLease_DisplayOnReacquires()
    {
        _pages.Seed("default", new SystemMonitorState());
        using var manager = CreateStarted();
        var view = Assert.Single(_views);

        _display.Raise(true);

        Assert.Equal(0, _metrics.ActiveLeases);
        Assert.False(view.IsShown);
        Assert.False(view.IsClosed);

        _display.Raise(false);

        Assert.True(view.IsShown);
        Assert.Equal(1, _metrics.ActiveLeases);
        Assert.Equal(2, _metrics.AcquireCount);
    }

    /// <summary>Paused = locked OR display off: ending only one of the two does not resume sampling.</summary>
    [Fact]
    public void LockAndDisplayOff_ResumesOnlyWhenBothAreOver()
    {
        _pages.Seed("default", new SystemMonitorState());
        using var manager = CreateStarted();
        var view = Assert.Single(_views);

        _lock.Raise(true);
        _display.Raise(true);
        _display.Raise(false);

        Assert.Equal(0, _metrics.ActiveLeases);
        Assert.False(view.IsShown);

        _display.Raise(true);
        _lock.Raise(false);

        Assert.Equal(0, _metrics.ActiveLeases);
        Assert.False(view.IsShown);

        _display.Raise(false);

        Assert.Equal(1, _metrics.ActiveLeases);
        Assert.True(view.IsShown);
    }

    /// <summary>A display already off when the manager starts: nothing is leased until it comes back.</summary>
    [Fact]
    public void Start_WhileDisplayOff_LeasesNothing()
    {
        _pages.Seed("default", new SystemMonitorState());
        _display.Raise(true);

        using var manager = CreateStarted();

        Assert.Equal(0, _metrics.ActiveLeases);
        Assert.False(manager.HoldsLease("default"));
    }

    /// <summary>Disposing the manager unsubscribes from the display monitor too.</summary>
    [Fact]
    public void Dispose_UnsubscribesFromDisplayPower()
    {
        var manager = CreateStarted();
        Assert.Equal(1, _display.SubscriberCount);

        manager.Dispose();

        Assert.Equal(0, _display.SubscriberCount);
    }

    /// <summary>Disposing the manager unsubscribes from the lock notifier.</summary>
    [Fact]
    public void Dispose_UnsubscribesFromSessionLock()
    {
        _pages.Seed("default", new SystemMonitorState());
        var manager = CreateStarted();
        Assert.Equal(1, _lock.SubscriberCount);

        manager.Dispose();

        Assert.Equal(0, _lock.SubscriberCount);
    }

    private SystemMonitorManager CreateStarted()
    {
        var manager = new SystemMonitorManager(
            _pages,
            _state.Object,
            _metrics,
            () =>
            {
                var view = new FakeSystemMonitorView();
                _views.Add(view);
                return view;
            },
            _lock,
            _display);
        manager.Start();
        return manager;
    }
}
