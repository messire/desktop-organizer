using System.Windows;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.UI.Interaction;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Rendering.Monitor;
using DesktopOrganizer.UI.ViewModels;
using Moq;

namespace DesktopOrganizer.Tests.Unit.Models;

/// <summary>Pure logic of the system monitor: block names and demand, layout, window placement and the settings list edits.</summary>
[Trait(UnitTests, "DesktopOrganizer.UI")]
public class SystemMonitorLayoutTests
{
    /// <summary>Unknown names and duplicates are dropped, spelling is canonicalized, order is kept.</summary>
    [Fact]
    public void Normalize_DropsUnknownAndDuplicates_KeepsOrder()
    {
        var result = SystemMonitorBlockNames.Normalize(["MAP", "nope", "clock", "map", "TopCpu"]);

        Assert.Equal(new[] { "map", "clock", "topCpu" }, result);
    }

    /// <summary>Each block asks only for the sections it draws; WAN only when enabled and only with the address block.</summary>
    [Fact]
    public void DemandFor_MapsBlocksToSections()
    {
        Assert.Equal(SystemMetricsDemand.None, SystemMonitorBlockNames.DemandFor(["clock", "map", "unknown"], wanIp: true));
        Assert.Equal(SystemMetricsDemand.Disk | SystemMetricsDemand.Cpu, SystemMonitorBlockNames.DemandFor(["disks", "cpu"], wanIp: false));
        Assert.Equal(SystemMetricsDemand.LanIp, SystemMonitorBlockNames.DemandFor(["ip"], wanIp: false));
        Assert.Equal(SystemMetricsDemand.LanIp | SystemMetricsDemand.WanIp, SystemMonitorBlockNames.DemandFor(["ip"], wanIp: true));
        Assert.Equal(SystemMetricsDemand.Ping, SystemMonitorBlockNames.DemandFor(["PING"], wanIp: true));
        Assert.Equal(SystemMetricsDemand.Processes | SystemMetricsDemand.Cpu, SystemMonitorBlockNames.DemandFor(["topCpu"], wanIp: false));
        Assert.Equal(SystemMetricsDemand.Processes, SystemMonitorBlockNames.DemandFor(["topRam"], wanIp: false));
        Assert.Equal(SystemMetricsDemand.Gpu, SystemMonitorBlockNames.DemandFor(["topGpu"], wanIp: false));
    }

    /// <summary>The full default set yields a strip like the reference skin: cluster, three lists, map card, no overlaps.</summary>
    [Fact]
    public void Build_DefaultBlocks_ArrangesStripWithoutOverlap()
    {
        var plan = SystemMonitorLayout.Build(SystemMonitorBlockNames.All, showWanIp: true);

        Assert.Equal(SystemMonitorBlockNames.All.Count, plan.Slots.Count);
        var clock = plan.Slots.Single(s => s.Name == "clock").Bounds;
        var disks = plan.Slots.Single(s => s.Name == "disks").Bounds;
        var cpu = plan.Slots.Single(s => s.Name == "cpu").Bounds;
        var net = plan.Slots.Single(s => s.Name == "net").Bounds;
        var topCpu = plan.Slots.Single(s => s.Name == "topCpu").Bounds;
        var map = plan.Slots.Single(s => s.Name == "map").Bounds;

        Assert.True(clock.Bottom < disks.Top);
        Assert.True(clock.Right < cpu.Left);
        Assert.True(cpu.Bottom < net.Top);
        Assert.Equal(cpu.Right, net.Right);
        Assert.True(net.Right < topCpu.Left);
        Assert.True(topCpu.Right < map.Left);
        Assert.True(map.Right <= plan.DesignSize.Width);

        var cards = plan.Slots.Where(s => s.DrawsChrome).Select(s => s.Bounds).Distinct().ToList();
        for (var i = 0; i < cards.Count; i++)
        {
            for (var j = i + 1; j < cards.Count; j++)
            {
                Assert.False(cards[i].IntersectsWith(cards[j]), $"cards {i} and {j} overlap");
            }
        }
    }

    /// <summary>Address and ping lines share the map card (only the map draws its background); without a map they get their own card.</summary>
    [Fact]
    public void Build_InfoGroup_SharesOrOwnsTheCard()
    {
        var withMap = SystemMonitorLayout.Build(["map", "ip", "ping"], showWanIp: true);
        Assert.Single(withMap.Slots, s => s.DrawsChrome);
        Assert.Equal(withMap.Slots[0].Bounds, withMap.Slots[2].Bounds);
        Assert.True(withMap.Slots[2].TextOrigin.Y > withMap.Slots[1].TextOrigin.Y);

        var noMap = SystemMonitorLayout.Build(["ip", "ping"], showWanIp: false);
        Assert.Single(noMap.Slots, s => s.DrawsChrome);
        Assert.True(noMap.Slots[0].DrawsChrome);
    }

    /// <summary>The persisted order decides where each group goes.</summary>
    [Fact]
    public void Build_FollowsPersistedOrder()
    {
        var plan = SystemMonitorLayout.Build(["topRam", "clock", "topCpu"], showWanIp: false);

        Assert.Equal(new[] { "topRam", "clock", "topCpu" }, plan.Slots.Select(s => s.Name));
        Assert.True(plan.Slots[0].Bounds.Right < plan.Slots[1].Bounds.Left);
        Assert.True(plan.Slots[1].Bounds.Right < plan.Slots[2].Bounds.Left);
    }

    /// <summary>With nothing enabled the plan is empty.</summary>
    [Fact]
    public void Build_NoBlocks_IsEmpty() => Assert.Empty(SystemMonitorLayout.Build([], showWanIp: false).Slots);

    /// <summary>A geometry that was never stored is placed at the bottom-left of the primary work area at the design size (shrunk to fit).</summary>
    [Fact]
    public void Placement_NeverPlaced_GoesBottomLeftOfPrimary()
    {
        var monitors = Monitors(new MonitorInfo("DISPLAY1", new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1040), true));

        var rect = SystemMonitorPlacement.Resolve(new SystemMonitorGeometry(), new Size(1500, 300), monitors.Object);

        Assert.Equal(new Rect(16, 1040 - 300 - 16, 1500, 300), rect);
    }

    /// <summary>A stored rectangle off every monitor is pulled back into the work area; an oversized one is clamped.</summary>
    [Fact]
    public void Placement_StoredOffScreen_IsClampedIntoWorkArea()
    {
        var monitors = Monitors(new MonitorInfo("DISPLAY1", new Rect(0, 0, 1000, 800), new Rect(0, 0, 1000, 760), true));
        var geometry = new SystemMonitorGeometry { X = 5000, Y = -300, Width = 3000, Height = 200 };

        var rect = SystemMonitorPlacement.Resolve(geometry, new Size(1500, 300), monitors.Object);

        Assert.Equal(new Rect(0, 0, 1000, 200), rect);
    }

    /// <summary>The stored monitor wins over the position when it is still connected.</summary>
    [Fact]
    public void Placement_StoredMonitorStillConnected_KeepsGeometry()
    {
        var second = new MonitorInfo("DISPLAY2", new Rect(1920, 0, 1920, 1080), new Rect(1920, 0, 1920, 1040), false);
        var monitors = Monitors(new MonitorInfo("DISPLAY1", new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1040), true));
        monitors.Setup(m => m.FindByDeviceName("DISPLAY2")).Returns(second);

        var rect = SystemMonitorPlacement.Resolve(
            new SystemMonitorGeometry { X = 2000, Y = 100, Width = 800, Height = 150, MonitorDeviceId = "DISPLAY2" },
            new Size(1500, 300),
            monitors.Object);

        Assert.Equal(new Rect(2000, 100, 800, 150), rect);
    }

    /// <summary>Switching a block on puts it where the default order puts it; unknown names stay put; switching off removes it.</summary>
    [Fact]
    public void WithBlock_InsertsInDefaultOrderAndKeepsUnknown()
    {
        var current = new[] { "clock", "future", "net", "map" };

        var added = SystemMonitorSettingsViewModel.WithBlock(current, "topCpu", true);
        var removed = SystemMonitorSettingsViewModel.WithBlock(current, "NET", false);

        Assert.Equal(new[] { "clock", "future", "net", "topCpu", "map" }, added);
        Assert.Equal(new[] { "clock", "future", "map" }, removed);
        Assert.Equal(new[] { "clock", "future", "net", "map" }, SystemMonitorSettingsViewModel.WithBlock(current, "clock", true));
    }

    private static Mock<IMonitorService> Monitors(MonitorInfo primary)
    {
        var mock = new Mock<IMonitorService>();
        mock.Setup(m => m.GetPrimaryMonitor()).Returns(primary);
        mock.Setup(m => m.FindMonitorAt(It.IsAny<Point>())).Returns((MonitorInfo?)null);
        mock.Setup(m => m.FindByDeviceName(It.IsAny<string>())).Returns((MonitorInfo?)null);
        return mock;
    }
}
