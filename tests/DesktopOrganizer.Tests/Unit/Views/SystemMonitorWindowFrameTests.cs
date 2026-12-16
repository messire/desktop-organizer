using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Tests.Helpers;
using DesktopOrganizer.UI.Controls;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Rendering.Monitor;
using DesktopOrganizer.UI.Services;
using DesktopOrganizer.UI.Theming;
using DesktopOrganizer.UI.Views;
using Moq;

namespace DesktopOrganizer.Tests.Unit.Views;

/// <summary>A monitor widget is framed by the fence panel's own chrome, whatever its size.</summary>
[Trait(UnitTests, "DesktopOrganizer.UI")]
public class SystemMonitorWindowFrameTests
{
    /// <summary>The frame takes the monitor's accent and surface, its edge stays where the card is at every scale, and gaps stay draggable.</summary>
    /// <param name="scale">The widget's scale.</param>
    [Theory]
    [InlineData(0.6)]
    [InlineData(1.0)]
    [InlineData(1.7)]
    public void Widget_UsesPanelChromeAroundTheCard(double scale)
    {
        StaTestRunner.Run(() =>
        {
            WpfApplicationHost.EnsureApplication();
            var appearance = new SystemMonitorAppearance { AccentColor = "#2FA8A0", TextColor = "#FFFFFF" };
            var window = CreateWindow(appearance);
            var root = (Grid)window.Content;
            var surface = root.Children.OfType<SystemMonitorSurface>().Single();
            var frame = root.Children.OfType<PanelChrome>().Single();
            var size = new Size(surface.DesignSize.Width * scale, surface.DesignSize.Height * scale);

            root.Measure(size);
            root.Arrange(new Rect(size));
            surface.Refresh(new SystemMetricsSnapshot(), new DateTime(2026, 12, 15, 10, 0, 0), true);
            root.UpdateLayout();

            Assert.Equal((Color)ColorConverter.ConvertFromString("#2FA8A0"), ((SolidColorBrush)frame.AccentBrush).Color);
            Assert.Equal(PanelVisualState.Idle, frame.VisualState);
            Assert.Equal((SystemMonitorLayout.WidgetMargin * scale) - PanelMetrics.ChromeOuterInset, frame.Margin.Left, 3);
            Assert.Same(surface, VisualTreeHelper.HitTest(surface, new Point(size.Width - 2, size.Height - 2))?.VisualHit);
        });
    }

    private static SystemMonitorWindow CreateWindow(SystemMonitorAppearance appearance)
    {
        var work = new Rect(0, 0, 1920, 1040);
        var monitor = new MonitorInfo(@"\\.\DISPLAY1", new Rect(0, 0, 1920, 1080), work, true);
        var monitors = new Mock<IMonitorService>();
        monitors.Setup(m => m.GetPrimaryMonitor()).Returns(monitor);
        monitors.Setup(m => m.GetMonitors()).Returns([monitor]);
        var localization = new Mock<ILocalizationService>();
        localization.Setup(l => l.GetString(It.IsAny<string>())).Returns("x");
        localization.Setup(l => l.CurrentCulture).Returns(System.Globalization.CultureInfo.InvariantCulture);

        var window = new SystemMonitorWindow(
            Mock.Of<IDesktopIntegrationService>(),
            FakeDesktopScale.Uniform().Object,
            monitors.Object,
            Mock.Of<ISystemMetricsService>(),
            localization.Object,
            Mock.Of<ILayoutEditModeService>(),
            Mock.Of<IAppSettings>(),
            Mock.Of<IConfirmationService>(),
            () => { },
            () => { })
        {
            WidgetKey = SystemMonitorBlockNames.TopCpu,
        };
        window.Initialize(new SystemMonitorState { Appearance = appearance });
        return window;
    }
}
