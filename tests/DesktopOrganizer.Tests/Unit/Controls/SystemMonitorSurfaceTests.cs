using System.Windows;
using System.Windows.Media;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Tests.Helpers;
using DesktopOrganizer.UI.Controls;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Rendering.Monitor;
using DesktopOrganizer.UI.Theming;

namespace DesktopOrganizer.Tests.Unit.Controls;

/// <summary>
/// <see cref="SystemMonitorSurface"/> redraws only the blocks whose data changed (checked through the per-block redraw
/// counter). The surface is built on an STA thread without a window or timer and driven through <c>Refresh</c>, which is
/// exactly what one timer tick does after copying the latest snapshot.
/// </summary>
[Trait(UnitTests, "DesktopOrganizer.UI")]
public class SystemMonitorSurfaceTests
{
    private static readonly DateTime T0 = new(2026, 12, 14, 10, 0, 0);

    /// <summary>The first refresh draws every block exactly once.</summary>
    [Fact]
    public void FirstRefresh_DrawsEveryBlockOnce()
    {
        StaTestRunner.Run(() =>
        {
            var surface = CreateSurface();

            surface.Refresh(Snapshot(), T0, true);

            Assert.Equal(SystemMonitorBlockNames.All.Count, surface.TotalRedrawCount);
            Assert.All(SystemMonitorBlockNames.All, name => Assert.Equal(1, surface.GetRedrawCount(name)));
        });
    }

    /// <summary>Identical data within the same second redraws nothing.</summary>
    [Fact]
    public void Refresh_SameDataSameSecond_RedrawsNothing()
    {
        StaTestRunner.Run(() =>
        {
            var surface = CreateSurface();
            var snapshot = Snapshot();
            surface.Refresh(snapshot, T0, true);
            var before = surface.TotalRedrawCount;

            surface.Refresh(snapshot, T0.AddMilliseconds(400), false);
            surface.Refresh(snapshot, T0.AddMilliseconds(800), true);

            Assert.Equal(before, surface.TotalRedrawCount);
        });
    }

    /// <summary>A new second with no new data redraws only the clock.</summary>
    [Fact]
    public void Refresh_NextSecondNoNewData_RedrawsOnlyClock()
    {
        StaTestRunner.Run(() =>
        {
            var surface = CreateSurface();
            var snapshot = Snapshot();
            surface.Refresh(snapshot, T0, true);
            var before = surface.TotalRedrawCount;

            surface.Refresh(snapshot, T0.AddSeconds(1), false);

            Assert.Equal(before + 1, surface.TotalRedrawCount);
            Assert.Equal(2, surface.GetRedrawCount(SystemMonitorBlockNames.Clock));
        });
    }

    /// <summary>A changed core load redraws the CPU block and nothing else.</summary>
    [Fact]
    public void Refresh_OneCoreChanged_RedrawsOnlyCpuBlock()
    {
        StaTestRunner.Run(() =>
        {
            var surface = CreateSurface();
            surface.Refresh(Snapshot(core0: 0.10), T0, true);
            var before = surface.TotalRedrawCount;

            surface.Refresh(Snapshot(core0: 0.55), T0, true);

            Assert.Equal(before + 1, surface.TotalRedrawCount);
            Assert.Equal(2, surface.GetRedrawCount(SystemMonitorBlockNames.Cpu));
        });
    }

    /// <summary>A changed ping redraws the ping block only; the address block, disks and map keep their drawing.</summary>
    [Fact]
    public void Refresh_PingChanged_RedrawsOnlyPingBlock()
    {
        StaTestRunner.Run(() =>
        {
            var surface = CreateSurface();
            surface.Refresh(Snapshot(pingMs: 23), T0, true);

            surface.Refresh(Snapshot(pingMs: 24), T0, true);

            Assert.Equal(2, surface.GetRedrawCount(SystemMonitorBlockNames.Ping));
            Assert.Equal(1, surface.GetRedrawCount(SystemMonitorBlockNames.Ip));
            Assert.Equal(1, surface.GetRedrawCount(SystemMonitorBlockNames.Disks));
            Assert.Equal(1, surface.GetRedrawCount(SystemMonitorBlockNames.Map));
        });
    }

    /// <summary>Disks redraw only when a drive value changes; the map is drawn once whatever happens.</summary>
    [Fact]
    public void Refresh_DiskChange_RedrawsDisksOnce_MapNever()
    {
        StaTestRunner.Run(() =>
        {
            var surface = CreateSurface();
            surface.Refresh(Snapshot(freeBytes: 100), T0, true);
            surface.Refresh(Snapshot(freeBytes: 100), T0, true);
            Assert.Equal(1, surface.GetRedrawCount(SystemMonitorBlockNames.Disks));

            surface.Refresh(Snapshot(freeBytes: 90), T0, true);
            surface.Refresh(Snapshot(freeBytes: 90), T0.AddSeconds(5), true);

            Assert.Equal(2, surface.GetRedrawCount(SystemMonitorBlockNames.Disks));
            Assert.Equal(1, surface.GetRedrawCount(SystemMonitorBlockNames.Map));
        });
    }

    /// <summary>The network graph advances with traffic but a flat (idle) history that stays flat does not redraw.</summary>
    [Fact]
    public void Refresh_Network_RedrawsWhileMovingNotWhileFlat()
    {
        StaTestRunner.Run(() =>
        {
            var surface = CreateSurface();
            surface.Refresh(Snapshot(), T0, true);
            surface.Refresh(Snapshot(), T0, true);
            surface.Refresh(Snapshot(), T0, true);
            Assert.Equal(1, surface.GetRedrawCount(SystemMonitorBlockNames.Net));

            surface.Refresh(Snapshot(down: 50_000, up: 2_000), T0, true);
            surface.Refresh(Snapshot(down: 50_000, up: 2_000), T0, true);

            Assert.Equal(3, surface.GetRedrawCount(SystemMonitorBlockNames.Net));
        });
    }

    /// <summary>A section without data ("n/a") draws without throwing and is not redrawn while it stays that way.</summary>
    [Fact]
    public void Refresh_EmptySnapshot_ShowsNotAvailableAndStaysQuiet()
    {
        StaTestRunner.Run(() =>
        {
            var surface = CreateSurface();
            var empty = new SystemMetricsSnapshot();

            surface.Refresh(empty, T0, true);
            var drawn = surface.TotalRedrawCount;
            surface.Refresh(empty, T0, true);

            Assert.Equal(SystemMonitorBlockNames.All.Count, drawn);
            Assert.Equal(drawn, surface.TotalRedrawCount);
        });
    }

    /// <summary>Unknown block names are skipped (case-insensitive known ones accepted) and the persisted order is kept.</summary>
    [Fact]
    public void Configure_SkipsUnknownBlocksAndKeepsOrder()
    {
        StaTestRunner.Run(() =>
        {
            var surface = CreateSurface(["MAP", "bogus", "clock", "Clock", "futureBlock"]);

            Assert.Equal(new[] { "map", "clock" }, surface.ActiveBlocks);
            surface.Refresh(Snapshot(), T0, true);
            Assert.Equal(2, surface.TotalRedrawCount);
        });
    }

    /// <summary>With no blocks at all nothing is created and refreshing is a no-op.</summary>
    [Fact]
    public void Configure_NoBlocks_IsEmptyAndSafe()
    {
        StaTestRunner.Run(() =>
        {
            var surface = CreateSurface([]);

            surface.Refresh(Snapshot(), T0, true);

            Assert.Empty(surface.ActiveBlocks);
            Assert.Equal(0, surface.TotalRedrawCount);
        });
    }

    /// <summary>Changing the labels (language switch) redraws every block once on the next refresh.</summary>
    [Fact]
    public void SetLabels_RedrawsEveryBlockOnNextRefresh()
    {
        StaTestRunner.Run(() =>
        {
            var surface = CreateSurface();
            var snapshot = Snapshot();
            surface.Refresh(snapshot, T0, true);

            surface.SetLabels(SystemMonitorLabels.Default with { TopCpu = "ТОП ЦП" }, System.Globalization.CultureInfo.GetCultureInfo("ru"));
            surface.Refresh(snapshot, T0, false);

            Assert.All(SystemMonitorBlockNames.All, name => Assert.Equal(2, surface.GetRedrawCount(name)));
        });
    }

    /// <summary>The next tick always lands just after the next whole second, so a displayed second is never skipped.</summary>
    /// <param name="millisecond">Millisecond of the second the tick happens at.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(500)]
    [InlineData(979)]
    [InlineData(999)]
    public void NextTickInterval_LandsJustAfterNextSecond(int millisecond)
    {
        var now = T0.AddMilliseconds(millisecond);

        var next = now + SystemMonitorSurface.NextTickInterval(now);

        Assert.Equal(T0.AddSeconds(1), new DateTime(next.Ticks - (next.Ticks % TimeSpan.TicksPerSecond)));
        Assert.True(next - T0.AddSeconds(1) is { TotalMilliseconds: >= 10 and <= 30 });
    }

    /// <summary>Every consecutive second drawn once: ticking at the aligned times redraws the clock each time.</summary>
    [Fact]
    public void Refresh_AlignedTicks_RedrawClockEverySecond()
    {
        StaTestRunner.Run(() =>
        {
            var surface = CreateSurface();
            var snapshot = Snapshot();
            var now = T0.AddMilliseconds(730);
            surface.Refresh(snapshot, now, true);

            for (var i = 0; i < 5; i++)
            {
                now += SystemMonitorSurface.NextTickInterval(now);
                surface.Refresh(snapshot, now, false);
            }

            Assert.Equal(6, surface.GetRedrawCount(SystemMonitorBlockNames.Clock));
        });
    }

    /// <summary>The ping block redraws when its text changes but not for an identical reply.</summary>
    [Fact]
    public void Refresh_SamePing_DoesNotRedrawPing()
    {
        StaTestRunner.Run(() =>
        {
            var surface = CreateSurface();
            surface.Refresh(Snapshot(pingMs: 23), T0, true);
            surface.Refresh(Snapshot(pingMs: 23), T0, true);

            Assert.Equal(1, surface.GetRedrawCount(SystemMonitorBlockNames.Ping));
        });
    }

    /// <summary>The load colour follows the reference skin: green below 50 %, yellow below 80 %, red above.</summary>
    [Fact]
    public void LoadBrush_GreenYellowRed()
    {
        var palette = SystemMonitorPalette.Create(_ => null, highContrast: false);

        Assert.Same(palette.Success, palette.LoadBrush(0.10));
        Assert.Same(palette.Success, palette.LoadBrush(0.49));
        Assert.Same(palette.Caution, palette.LoadBrush(0.50));
        Assert.Same(palette.Caution, palette.LoadBrush(0.79));
        Assert.Same(palette.Critical, palette.LoadBrush(0.80));
    }

    /// <summary>In high contrast the card and the bar track are opaque.</summary>
    [Fact]
    public void Palette_HighContrast_UsesOpaqueFills()
    {
        var normal = SystemMonitorPalette.Create(_ => null, highContrast: false);
        var contrast = SystemMonitorPalette.Create(_ => null, highContrast: true);

        Assert.True(normal.Card.Opacity < 1);
        Assert.Equal(1, contrast.Card.Opacity);
        Assert.Equal(1, contrast.BarTrack.Opacity);
    }

    /// <summary>The text color picks a light or dark card like a panel does, whatever the application theme is.</summary>
    /// <param name="text">The text color.</param>
    /// <param name="accent">The accent color.</param>
    /// <param name="light">Whether the card is expected to be light.</param>
    [Theory]
    [InlineData("#FFFFFF", "#241F23", false)]
    [InlineData("#1A1A1A", "#3A7BD5", true)]
    public void Palette_CustomColors_CardFollowsTextAndAccent(string text, string accent, bool light)
    {
        var appearance = new SystemMonitorAppearance { TextColor = text, AccentColor = accent };
        var opposite = new SolidColorBrush(light ? Colors.Black : Colors.White);
        var palette = SystemMonitorPalette.Create(key => key == ThemeKeys.SurfaceCard ? opposite : null, highContrast: false, appearance);

        var card = ((SolidColorBrush)palette.Card).Color;
        var accentColor = (Color)ColorConverter.ConvertFromString(accent)!;
        var expected = SurfaceComposer.Mix(
            light ? SurfaceComposer.LightNeutralBase : SurfaceComposer.DarkNeutralBase, accentColor, SurfaceComposer.AmbientAccentRatio);

        Assert.Equal(expected, card);
        foreach (var color in new[] { ((SolidColorBrush)palette.Primary).Color, ((SolidColorBrush)palette.Accent).Color, palette.SuccessColor, palette.CautionColor, palette.CriticalColor })
        {
            Assert.True(ContrastCalculator.ContrastRatio(color, card) >= ContrastCalculator.MinimumIconContrast, $"{color} on {card}");
        }
    }

    /// <summary>High contrast ignores the custom colors.</summary>
    [Fact]
    public void Palette_HighContrast_IgnoresCustomCard()
    {
        var appearance = new SystemMonitorAppearance { TextColor = "#1A1A1A", AccentColor = "#3A7BD5" };

        var custom = SystemMonitorPalette.Create(_ => null, highContrast: true, appearance);
        var system = SystemMonitorPalette.Create(_ => null, highContrast: true);

        Assert.Equal(((SolidColorBrush)system.Card).Color, ((SolidColorBrush)custom.Card).Color);
    }

    /// <summary>A widget window with other proportions redraws the drawn block at once into the whole room; the same size again draws nothing.</summary>
    [Fact]
    public void WidgetResize_FillsTheWindowWithoutDistortion()
    {
        StaTestRunner.Run(() =>
        {
            var surface = new SystemMonitorSurface { ResourceLookup = _ => null };
            surface.Configure(SystemMonitorBlockNames.All, showWanIp: true, SystemMonitorBlockNames.Disks);
            var design = surface.DesignSize;
            Arrange(surface, design.Width, design.Height);
            surface.Refresh(Snapshot(), T0, true);
            var narrow = VisualTreeHelper.GetDrawing((DrawingVisual)VisualTreeHelper.GetChild(surface, 0)).Bounds;
            var before = surface.TotalRedrawCount;

            Arrange(surface, design.Width * 2, design.Height);
            var visual = (DrawingVisual)VisualTreeHelper.GetChild(surface, 0);

            Assert.Equal(before + 1, surface.TotalRedrawCount);
            Assert.Equal(Matrix.Identity, visual.Transform.Value);
            Assert.Equal(narrow.Width + design.Width, VisualTreeHelper.GetDrawing(visual).Bounds.Width, 1);

            Arrange(surface, design.Width * 2, design.Height);
            Assert.Equal(before + 1, surface.TotalRedrawCount);
        });
    }

    private static void Arrange(SystemMonitorSurface surface, double width, double height)
    {
        surface.Measure(new Size(width, height));
        surface.Arrange(new Rect(0, 0, width, height));
        surface.UpdateLayout();
    }

    private static SystemMonitorSurface CreateSurface(IEnumerable<string>? blocks = null)
    {
        var surface = new SystemMonitorSurface { ResourceLookup = _ => null };
        surface.Configure(blocks ?? SystemMonitorBlockNames.All, showWanIp: true);
        return surface;
    }

    private static long _netSequence;

    private static SystemMetricsSnapshot Snapshot(double core0 = 0.10, int pingMs = 23, double down = 0, double up = 0, ulong freeBytes = 100)
    {
        var s = new SystemMetricsSnapshot();
        var cores = new double[16];
        cores[0] = core0;
        s.SetCpu(true, 0.2, cores);
        s.HasTopCpu = true;
        s.TopCpu.Add(0.05, 10, "chrome.exe");
        s.HasTopRam = true;
        s.TopRam.Add(2048d * 1024 * 1024, 10, "chrome.exe");
        s.HasTopGpu = true;
        s.TopGpu.Add(0.02, 11, "dwm.exe");
        s.SetNet(true, down, up);
        s.NetSequence = Interlocked.Increment(ref _netSequence);
        s.SetDisks([new SystemMetricsDiskInfo('C', true, freeBytes, 1000)]);
        s.SetLan(true, 0x0100A8C0u, "192.168.0.1");
        s.SetWan("203.0.113.7");
        s.SetPing(true, SystemMetricsPingStatus.Reply, pingMs);
        s.Version = 1;
        return s;
    }
}
