using System.Windows;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Tests.Helpers;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Rendering.Monitor;
using DesktopOrganizer.UI.Services;
using DesktopOrganizer.UI.ViewModels;
using Moq;

namespace DesktopOrganizer.Tests.Unit.ViewModels;

/// <summary>The system monitor settings section: ping host validation, block guards and remove confirmation.</summary>
[Trait(UnitTests, "DesktopOrganizer.UI")]
public class SystemMonitorSettingsViewModelTests
{
    /// <summary>An unacceptable host keeps the previous one, is not applied, and still raises so the text box snaps back.</summary>
    [Fact]
    public void PingHost_Invalid_KeepsPreviousAndRaises()
    {
        StaTestRunner.Run(() =>
        {
            var (vm, manager, _) = Create(new SystemMonitorState { PingHost = "8.8.8.8" });
            var raised = 0;
            vm.PropertyChanged += (_, e) => raised += e.PropertyName == nameof(vm.PingHost) ? 1 : 0;

            vm.PingHost = "https://example.com:443/x";

            Assert.Equal("8.8.8.8", vm.PingHost);
            Assert.Equal(1, raised);
            manager.Verify(m => m.Update(It.IsAny<Func<SystemMonitorState, SystemMonitorState>>()), Times.Never);
        });
    }

    /// <summary>A normalized-but-equal value raises too (so trailing spaces vanish from the box) without writing state.</summary>
    [Fact]
    public void PingHost_SameAfterTrim_RaisesWithoutUpdate()
    {
        StaTestRunner.Run(() =>
        {
            var (vm, manager, _) = Create(new SystemMonitorState { PingHost = "8.8.8.8" });
            var raised = 0;
            vm.PropertyChanged += (_, e) => raised += e.PropertyName == nameof(vm.PingHost) ? 1 : 0;

            vm.PingHost = " 8.8.8.8 ";

            Assert.Equal(1, raised);
            manager.Verify(m => m.Update(It.IsAny<Func<SystemMonitorState, SystemMonitorState>>()), Times.Never);
        });
    }

    /// <summary>A valid new host is applied through the manager.</summary>
    [Fact]
    public void PingHost_Valid_UpdatesManager()
    {
        StaTestRunner.Run(() =>
        {
            var (vm, manager, _) = Create(new SystemMonitorState());

            vm.PingHost = "example.com";

            Assert.Equal("example.com", vm.PingHost);
            manager.Verify(m => m.Update(It.IsAny<Func<SystemMonitorState, SystemMonitorState>>()), Times.Once);
        });
    }

    /// <summary>The ping host and WAN controls follow the Ping / Address block flags.</summary>
    [Fact]
    public void IsPingAndIpEnabled_FollowBlocks()
    {
        StaTestRunner.Run(() =>
        {
            var (vm, _, _) = Create(new SystemMonitorState { Blocks = ["clock", "ip"] });

            Assert.False(vm.IsPingEnabled);
            Assert.True(vm.IsIpEnabled);
        });
    }

    /// <summary>The last remaining block cannot be switched off, and its checkbox is disabled.</summary>
    [Fact]
    public void LastBlock_CannotBeSwitchedOff()
    {
        StaTestRunner.Run(() =>
        {
            var (vm, manager, _) = Create(new SystemMonitorState { Blocks = ["clock"] });
            var clock = vm.Blocks.Single(b => b.Name == SystemMonitorBlockNames.Clock);
            Assert.False(clock.CanToggle);

            clock.IsEnabled = false;

            Assert.True(clock.IsEnabled);
            manager.Verify(m => m.Update(It.IsAny<Func<SystemMonitorState, SystemMonitorState>>()), Times.Never);
        });
    }

    /// <summary>Remove asks first and does nothing on "No".</summary>
    [Fact]
    public void Remove_AsksConfirmation()
    {
        StaTestRunner.Run(() =>
        {
            var (vm, manager, confirmation) = Create(new SystemMonitorState());
            confirmation.Setup(c => c.Confirm(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<MessageBoxImage>())).Returns(false);
            vm.RemoveCommand.Execute(null);
            manager.Verify(m => m.RemoveFromCurrentPage(), Times.Never);

            confirmation.Setup(c => c.Confirm(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<MessageBoxImage>())).Returns(true);
            vm.RemoveCommand.Execute(null);
            manager.Verify(m => m.RemoveFromCurrentPage(), Times.Once);
        });
    }

    /// <summary>The description names the active page.</summary>
    [Fact]
    public void OnPageDescription_NamesActivePage()
    {
        StaTestRunner.Run(() =>
        {
            var (vm, _, _) = Create(new SystemMonitorState());

            Assert.Contains("Page 1", vm.OnPageDescription, StringComparison.Ordinal);
        });
    }

    private static (SystemMonitorSettingsViewModel Vm, Mock<ISystemMonitorManager> Manager, Mock<IConfirmationService> Confirmation) Create(SystemMonitorState? state)
    {
        var manager = new Mock<ISystemMonitorManager>();
        manager.SetupGet(m => m.Current).Returns(state);
        var pages = new Mock<IPageManager>();
        pages.SetupGet(p => p.CurrentPage).Returns("page-1");
        pages.Setup(p => p.GetPageName("page-1")).Returns("Page 1");
        var confirmation = new Mock<IConfirmationService>();
        var vm = new SystemMonitorSettingsViewModel(manager.Object, TestLocalization.English, pages.Object, confirmation.Object, Mock.Of<IColorPickerService>());
        return (vm, manager, confirmation);
    }
}
