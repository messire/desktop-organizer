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
    /// <summary>With address or ping lines, the map gets its own area left of the text column, so text never overlaps the map.</summary>
    [Fact]
    public void Build_MapWithText_TextColumnIsRightOfMapArea()
    {
        var plan = SystemMonitorLayout.Build(["ip", "ping", "map"], showWanIp: true);

        var map = plan.Slots.Single(s => s.Name == SystemMonitorBlockNames.Map);
        var ip = plan.Slots.Single(s => s.Name == SystemMonitorBlockNames.Ip);
        var ping = plan.Slots.Single(s => s.Name == SystemMonitorBlockNames.Ping);
        Assert.True(map.Content.Width > 0);
        Assert.True(map.Content.Right <= ip.TextOrigin.X, $"map area ends at {map.Content.Right}, text starts at {ip.TextOrigin.X}");
        Assert.True(map.Content.Right <= ping.TextOrigin.X);
        Assert.True(map.Bounds.Contains(map.Content));
    }

    /// <summary>Every block lands in exactly one widget; map, address and ping share the info widget; each widget's slots sit inside its own design size.</summary>
    [Fact]
    public void BuildWidgets_OneWindowPerBlock_InfoCardShared()
    {
        var blocks = SystemMonitorBlockNames.Normalize(SystemMonitorState.DefaultBlocks);

        var widgets = SystemMonitorLayout.BuildWidgets(blocks, showWanIp: true);

        Assert.Equal(new[] { "clock", "disks", "cpu", "net", "topCpu", "topGpu", "topRam", SystemMonitorLayout.InfoWidget }, widgets.Select(w => w.Key));
        var info = widgets.Single(w => w.Key == SystemMonitorLayout.InfoWidget);
        Assert.Equal(new[] { "map", "ip", "ping" }, info.Plan.Slots.Select(s => s.Name).OrderBy(n => n == "map" ? 0 : n == "ip" ? 1 : 2));
        foreach (var widget in widgets)
        {
            var area = new Rect(widget.Plan.DesignSize);
            Assert.All(widget.Plan.Slots, s => Assert.True(area.Contains(s.Bounds), $"{widget.Key}: {s.Bounds} outside {area}"));
            Assert.Equal(widget.StripRect.Size, widget.Plan.DesignSize);
        }
    }

    /// <summary>Neighbouring widgets touch without overlapping, so the default arrangement looks like the strip.</summary>
    [Fact]
    public void BuildWidgets_NeighboursDoNotOverlap()
    {
        var widgets = SystemMonitorLayout.BuildWidgets(SystemMonitorBlockNames.Normalize(SystemMonitorState.DefaultBlocks), showWanIp: false);

        for (var i = 0; i < widgets.Count; i++)
        {
            for (var j = i + 1; j < widgets.Count; j++)
            {
                var overlap = Rect.Intersect(widgets[i].StripRect, widgets[j].StripRect);
                Assert.True(overlap.IsEmpty || overlap.Width * overlap.Height < 0.001, $"{widgets[i].Key} overlaps {widgets[j].Key}");
            }
        }
    }

    /// <summary>A widget never moved starts at its place in the strip, at the strip's position and scale.</summary>
    [Fact]
    public void WidgetGroup_DefaultGeometry_FollowsStripPlacementAndScale()
    {
        var monitors = Monitors(new MonitorInfo("DISPLAY1", new Rect(0, 0, 4000, 2000), new Rect(0, 0, 4000, 1960), true));
        var blocks = SystemMonitorBlockNames.Normalize(SystemMonitorState.DefaultBlocks);
        var strip = SystemMonitorLayout.Build(blocks, false).DesignSize;
        var state = new SystemMonitorState
        {
            Geometry = new SystemMonitorGeometry { X = 100, Y = 200, Width = (int)strip.Width / 2, Height = (int)strip.Height / 2 },
        };
        var widget = SystemMonitorLayout.BuildWidgets(blocks, false).Single(w => w.Key == "topCpu");

        var geometry = DesktopOrganizer.UI.Views.SystemMonitorWidgetGroup.DefaultGeometry(state, widget, strip, monitors.Object);

        Assert.Equal((int)Math.Round(100 + (widget.StripRect.X / 2)), geometry.X);
        Assert.Equal((int)Math.Round(200 + (widget.StripRect.Y / 2)), geometry.Y);
        Assert.Equal((int)Math.Round(widget.StripRect.Width / 2), geometry.Width);
    }

    /// <summary>A map without text keeps the whole card.</summary>
    [Fact]
    public void Build_MapAlone_UsesWholeCard()
    {
        var map = SystemMonitorLayout.Build(["map"], showWanIp: false).Slots.Single();

        Assert.Equal(map.Bounds, map.Content);
    }

    /// <summary>The equirectangular projection matches the map asset: lon -180..180 → x 0..1800, lat 84..-58 → y 0..710, clamped.</summary>
    [Fact]
    public void MapProject_MatchesAssetProjection()
    {
        Assert.Equal(new Point(0, 0), MapBlock.Project(new GeoPoint(84, -180)));
        Assert.Equal(new Point(1800, 710), MapBlock.Project(new GeoPoint(-58, 180)));
        Assert.Equal(new Point(900, 420), MapBlock.Project(new GeoPoint(0, 0)));
        Assert.Equal(new Point(900, 0), MapBlock.Project(new GeoPoint(89, 0)));
        Assert.Equal(new Point(900, 710), MapBlock.Project(new GeoPoint(-80, 0)));
    }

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
        Assert.Equal(SystemMetricsDemand.None, SystemMonitorBlockNames.DemandFor(["clock", "map", "unknown"], wanIp: false));
        Assert.Equal(SystemMetricsDemand.WanIp, SystemMonitorBlockNames.DemandFor(["clock", "map", "unknown"], wanIp: true));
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

    /// <summary>A reflow after a block toggle keeps the scale of each axis and pulls the new size into the work area.</summary>
    [Fact]
    public void Reflow_KeepsScalePerAxisAndClampsIntoWorkArea()
    {
        var work = new Rect(0, 0, 1000, 800);

        var rect = SystemMonitorPlacement.Reflow(new Rect(700, 500, 300, 300), new Size(200, 300), new Size(400, 300), work);

        Assert.Equal(new Rect(400, 500, 600, 300), rect);
    }

    /// <summary>A configuration change that keeps the design (a color, say) leaves the size the user chose alone.</summary>
    [Fact]
    public void Reflow_SameDesign_KeepsBounds()
    {
        var bounds = new Rect(10, 20, 700, 90);

        Assert.Equal(bounds, SystemMonitorPlacement.Reflow(bounds, new Size(200, 300), new Size(200, 300), new Rect(0, 0, 500, 400)));
    }

    /// <summary>The window around a resized card keeps the card in place, with the margin at the content's scale.</summary>
    [Fact]
    public void WindowForCard_AddsMarginAtTheSmallerScale()
    {
        var window = SystemMonitorPlacement.WindowForCard(new Rect(100, 100, 400, 100), new Size(108, 58), 4);

        Assert.Equal(new Rect(92, 92, 416, 116), window);
        Assert.Equal(2, Math.Min(window.Width / 108, window.Height / 58), 6);
    }

    /// <summary>A stretched map widget gives the room to the map; the address column keeps its width at the right.</summary>
    [Fact]
    public void Stretch_MapWidget_TextColumnStaysRightOfTheMap()
    {
        var plan = SystemMonitorLayout.BuildWidgets(["map", "ip", "ping"], showWanIp: true).Single().Plan;

        var stretched = SystemMonitorLayout.Stretch(plan, new Size(100, 50));

        Assert.Equal(new Size(plan.DesignSize.Width + 100, plan.DesignSize.Height + 50), stretched.DesignSize);
        for (var i = 0; i < plan.Slots.Count; i++)
        {
            Assert.Equal(plan.Slots[i].Bounds.Width + 100, stretched.Slots[i].Bounds.Width);
            Assert.Equal(plan.Slots[i].Bounds.Height + 50, stretched.Slots[i].Bounds.Height);
        }

        Assert.Equal(plan.Slots[0].Content.Right + 100, stretched.Slots[0].Content.Right);
        Assert.Equal(plan.Slots[1].TextOrigin.X + 100, stretched.Slots[1].TextOrigin.X);
        Assert.Equal(plan.Slots[1].TextRight + 100, stretched.Slots[1].TextRight);
    }

    /// <summary>A drag that stays reachable is untouched; one that leaves less than 48 DIP on a monitor is pulled back.</summary>
    [Fact]
    public void ClampMove_KeepsAtLeast48DipOnAMonitor()
    {
        var monitors = Monitors(new MonitorInfo("DISPLAY1", new Rect(0, 0, 1000, 800), new Rect(0, 0, 1000, 760), true));
        monitors.Setup(m => m.GetMonitors()).Returns([new MonitorInfo("DISPLAY1", new Rect(0, 0, 1000, 800), new Rect(0, 0, 1000, 760), true)]);

        var inside = new Rect(-300, 10, 400, 200);
        var farRight = new Rect(5000, 10, 400, 200);
        var farUp = new Rect(100, -1000, 400, 200);

        Assert.Equal(inside, SystemMonitorPlacement.ClampMove(inside, monitors.Object));
        Assert.Equal(new Rect(952, 10, 400, 200), SystemMonitorPlacement.ClampMove(farRight, monitors.Object));
        Assert.Equal(new Rect(100, -152, 400, 200), SystemMonitorPlacement.ClampMove(farUp, monitors.Object));
    }

    /// <summary>Only a host name, an IPv4 address, or blank (the default) is accepted as a ping host.</summary>
    /// <param name="input">What the user typed.</param>
    /// <param name="expected">The accepted host, or <see langword="null"/> when rejected.</param>
    [Theory]
    [InlineData("example.com", "example.com")]
    [InlineData("  8.8.8.8 ", "8.8.8.8")]
    [InlineData("my-router_1.lan", "my-router_1.lan")]
    [InlineData("", SystemMonitorState.DefaultPingHost)]
    [InlineData("   ", SystemMonitorState.DefaultPingHost)]
    [InlineData("https://example.com", null)]
    [InlineData("example.com:80", null)]
    [InlineData("example.com/path", null)]
    [InlineData("two words", null)]
    [InlineData("::1", null)]
    [InlineData("300.1.1.1", null)]
    [InlineData("1.1.1", null)]
    [InlineData("-bad.com", null)]
    [InlineData("a..b", null)]
    public void NormalizePingHost_AcceptsOnlyHostOrIpv4(string input, string? expected)
        => Assert.Equal(expected, SystemMonitorSettingsViewModel.NormalizePingHost(input));

    private static Mock<IMonitorService> Monitors(MonitorInfo primary)
    {
        var mock = new Mock<IMonitorService>();
        mock.Setup(m => m.GetPrimaryMonitor()).Returns(primary);
        mock.Setup(m => m.FindMonitorAt(It.IsAny<Point>())).Returns((MonitorInfo?)null);
        mock.Setup(m => m.FindByDeviceName(It.IsAny<string>())).Returns((MonitorInfo?)null);
        return mock;
    }
}
