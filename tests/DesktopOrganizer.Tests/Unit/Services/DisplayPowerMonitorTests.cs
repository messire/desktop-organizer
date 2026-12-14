using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Services.Interfaces;
using Moq;

namespace DesktopOrganizer.Tests.Unit.Services;

/// <summary>
/// Unit tests for <see cref="DisplayPowerMonitor"/> against a mocked <see cref="INativeApi"/>: the window procedure
/// handed to <see cref="INativeApi.CreateMessageWindow"/> is captured and driven directly (same technique as
/// <see cref="ExplorerRestartMonitorTests"/>). The <c>lParam</c> of a power message encodes the display state the mock
/// "reads" from it.
/// </summary>
[Trait(UnitTests, nameof(DesktopOrganizer.Services))]
public class DisplayPowerMonitorTests
{
    private static readonly IntPtr ListenerHwnd = new(0x1234);
    private static readonly IntPtr Registration = new(0x5678);

    private readonly Mock<INativeApi> _nativeApi = new();
    private readonly Mock<IAppLog> _log = new();
    private readonly DisplayPowerMonitor _sut;
    private readonly List<bool> _raised = [];
    private NativeWindowProc? _wndProc;

    /// <summary>Initializes a new instance of the <see cref="DisplayPowerMonitorTests"/> class with a happy-path native layer.</summary>
    public DisplayPowerMonitorTests()
    {
        _nativeApi
            .Setup(api => api.CreateMessageWindow(It.IsAny<string>(), It.IsAny<NativeWindowProc>()))
            .Callback<string, NativeWindowProc>((_, proc) => _wndProc = proc)
            .Returns(new NativeMessageWindow(ListenerHwnd, 42, 0));
        _nativeApi.Setup(api => api.RegisterPowerSettingNotification(ListenerHwnd, DisplayPowerMonitor.ConsoleDisplayState)).Returns(Registration);
        _nativeApi.Setup(api => api.SetTimer(ListenerHwnd, DisplayPowerMonitor.SettleTimerId, DisplayPowerMonitor.SettleIntervalMs)).Returns(true);
        _nativeApi
            .Setup(api => api.TryReadPowerSettingDword(It.IsAny<IntPtr>(), out It.Ref<Guid>.IsAny, out It.Ref<uint>.IsAny))
            .Returns(new TryReadDword((IntPtr lParam, out Guid setting, out uint value) =>
            {
                setting = DisplayPowerMonitor.ConsoleDisplayState;
                value = (uint)lParam - 1;
                return true;
            }));

        _sut = new DisplayPowerMonitor(_nativeApi.Object, _log.Object);
    }

    private delegate bool TryReadDword(IntPtr lParam, out Guid setting, out uint value);

    /// <summary>The first subscriber creates the window and registers for the display state; the last one releases both.</summary>
    [Fact]
    public void Subscription_StartsAndStopsListening()
    {
        Action<bool> handler = _raised.Add;

        _sut.DisplayOffChanged += handler;

        Assert.True(_sut.IsListening);
        _nativeApi.Verify(api => api.RegisterPowerSettingNotification(ListenerHwnd, DisplayPowerMonitor.ConsoleDisplayState), Times.Once);

        _sut.DisplayOffChanged -= handler;

        Assert.False(_sut.IsListening);
        _nativeApi.Verify(api => api.UnregisterPowerSettingNotification(Registration), Times.Once);
        _nativeApi.Verify(api => api.DestroyMessageWindow(It.Is<NativeMessageWindow>(w => w.Handle == ListenerHwnd)), Times.Once);
    }

    /// <summary>Display off is raised from the settle timer, not inside the power broadcast; dimmed counts as on.</summary>
    [Fact]
    public void DisplayOff_IsRaisedFromTimer_DimmedCountsAsOn()
    {
        _sut.DisplayOffChanged += _raised.Add;

        Power(state: 0);
        Assert.Empty(_raised);

        Tick();
        Assert.Equal([true], _raised);
        Assert.True(_sut.IsDisplayOff);

        Power(state: 2);
        Tick();
        Assert.Equal([true, false], _raised);
        Assert.False(_sut.IsDisplayOff);
    }

    /// <summary>A burst off → on before the timer fires folds into nothing; an unchanged state raises nothing.</summary>
    [Fact]
    public void Burst_FoldsIntoLastState()
    {
        _sut.DisplayOffChanged += _raised.Add;

        Power(state: 0);
        Power(state: 1);
        Tick();
        Power(state: 1);
        Tick();

        Assert.Empty(_raised);
    }

    /// <summary>Registration failing degrades to "never off" and releases the window.</summary>
    [Fact]
    public void RegistrationFailure_ReleasesWindow()
    {
        _nativeApi.Setup(api => api.RegisterPowerSettingNotification(ListenerHwnd, DisplayPowerMonitor.ConsoleDisplayState)).Returns(IntPtr.Zero);

        _sut.DisplayOffChanged += _raised.Add;

        Assert.False(_sut.IsListening);
        Assert.False(_sut.IsDisplayOff);
        _nativeApi.Verify(api => api.DestroyMessageWindow(It.IsAny<NativeMessageWindow>()), Times.Once);
    }

    /// <summary>Dispose unregisters and destroys the window even with handlers still attached.</summary>
    [Fact]
    public void Dispose_ReleasesEverything()
    {
        _sut.DisplayOffChanged += _raised.Add;

        _sut.Dispose();

        Assert.False(_sut.IsListening);
        _nativeApi.Verify(api => api.UnregisterPowerSettingNotification(Registration), Times.Once);
    }

    private void Power(uint state)
        => _wndProc!(ListenerHwnd, DisplayPowerMonitor.WmPowerBroadcast, DisplayPowerMonitor.PbtPowerSettingChange, (IntPtr)(state + 1));

    private void Tick()
        => _wndProc!(ListenerHwnd, DisplayPowerMonitor.WmTimer, DisplayPowerMonitor.SettleTimerId, IntPtr.Zero);
}
