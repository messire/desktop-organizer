using DesktopOrganizer.Services;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Services.Interfaces;
using DesktopOrganizer.Services.Models.SystemMetrics;
using DesktopOrganizer.Tests.Fakes;
using Moq;

namespace DesktopOrganizer.Tests.Unit.Services;

/// <summary>
/// Tests for <see cref="SystemMetricsService"/> (system-monitor plan §1.4 "Сервис") on a hand-written fake native
/// layer. The real sampling thread runs, with every period divided by <see cref="PeriodScale"/> so a pass takes
/// milliseconds; conditions are awaited, never slept for, except where the point is that nothing happens.
/// </summary>
[Trait(UnitTests, nameof(DesktopOrganizer.Services))]
public class SystemMetricsServiceTests : IDisposable
{
    private const double PeriodScale = 100;
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(250);

    private readonly FakeSystemMetricsApi _api = new();
    private readonly FakeWanIpSource _wan = new();
    private readonly Mock<IAppLog> _log = new();
    private readonly SystemMetricsService _sut;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMetricsServiceTests"/> class.
    /// </summary>
    public SystemMetricsServiceTests()
    {
        _api.SetCoreCount(4);
        _api.AutoIdleStep = 60;
        _api.AutoKernelStep = 100;
        _api.Processes = [new FakeSystemMetricsProcess(10, 1, "a.exe") { PrivateBytes = 5 }];
        _api.Interfaces = [new NetworkInterfaceRow { InterfaceLuid = 1, Type = 6, OperStatus = NetworkInterfaceRow.OperStatusUp, Flags = NetworkInterfaceRow.FlagHardwareInterface }];
        _api.AutoOctetStep = 1000;
        _api.Drives = [new FakeSystemMetricsDrive('C', 3, 100, 500)];
        _sut = new SystemMetricsService(_api, _log.Object, _wan, PeriodScale);
    }

    /// <summary>Disposes the service under test.</summary>
    public void Dispose()
    {
        _sut.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>With no lease the native layer is never touched and nothing is published.</summary>
    [Fact]
    public void NoLease_NeverCallsApi()
    {
        Thread.Sleep(QuietPeriod);

        Assert.Equal(0, _api.TotalCalls);
        long version = 0;
        Assert.False(_sut.TryCopyLatest(new SystemMetricsSnapshot(), ref version));
    }

    /// <summary>A lease for nothing is a harmless no-op.</summary>
    [Fact]
    public void Acquire_None_DoesNothing()
    {
        using (_sut.Acquire(SystemMetricsDemand.None))
        {
            Thread.Sleep(QuietPeriod);
        }

        Assert.Equal(0, _api.TotalCalls);
    }

    /// <summary>A CPU-only lease samples the CPU and never touches the other sources.</summary>
    [Fact]
    public void Acquire_CpuOnly_DoesNotCallProcessOrOtherSamplers()
    {
        using var lease = _sut.Acquire(SystemMetricsDemand.Cpu);

        AwaitTrue(() => _api.ProcessorPerformanceCalls >= 4);
        Thread.Sleep(50);

        Assert.Equal(0, _api.ProcessInformationCalls);
        Assert.Equal(0, _api.InterfaceTableCalls);
        Assert.Equal(0, _api.LogicalDrivesCalls);
        Assert.Equal(0, _api.PdhOpenCalls);
        Assert.Equal(0, _api.IcmpCreateCalls);
        Assert.Equal(0, _api.AdapterCalls);

        var snapshot = new SystemMetricsSnapshot();
        long version = 0;
        AwaitTrue(() => _sut.TryCopyLatest(snapshot, ref version) && snapshot.HasCpu);
        Assert.Equal(4, snapshot.CoreCount);
        Assert.Equal(0.4, snapshot.TotalCpuUsage, 6);
        Assert.False(snapshot.HasTopCpu);
        Assert.False(snapshot.HasNet);
    }

    /// <summary>Every demanded section appears in the published snapshot with its values.</summary>
    [Fact]
    public void Acquire_ProcessesNetDisk_PublishesEverySection()
    {
        using var lease = _sut.Acquire(SystemMetricsDemand.Processes | SystemMetricsDemand.Net | SystemMetricsDemand.Disk);

        var snapshot = new SystemMetricsSnapshot();
        long version = 0;
        AwaitTrue(() => _sut.TryCopyLatest(snapshot, ref version) && snapshot.HasNet && snapshot.HasTopRam && snapshot.HasDisks);

        Assert.Equal("a.exe", snapshot.TopRam.NameAt(0));
        Assert.Equal(5, snapshot.TopRam.ValueAt(0));
        Assert.True(snapshot.NetDownBytesPerSecond > 0);
        Assert.Equal(1, snapshot.DiskCount);
        Assert.Equal(new SystemMetricsDiskInfo('C', true, 100, 500), snapshot.GetDisk(0));
        Assert.False(snapshot.HasCpu);
    }

    /// <summary>Demanding only the GPU runs the process sampler (for names) but publishes no process lists.</summary>
    [Fact]
    public void Acquire_GpuOnly_RunsProcessSamplerButPublishesNoProcessLists()
    {
        _api.RecordCalls = true;
        using var lease = _sut.Acquire(SystemMetricsDemand.Gpu);

        AwaitTrue(() => _api.PdhOpenCalls >= 1 && _api.ProcessInformationCalls >= 1);
        var snapshot = new SystemMetricsSnapshot();
        long version = 0;
        AwaitTrue(() => _sut.TryCopyLatest(snapshot, ref version));

        Assert.False(snapshot.HasTopCpu);
        Assert.False(snapshot.HasTopRam);
        Assert.Equal(0, snapshot.TopRam.Count);
    }

    /// <summary>In one pass the process sampler runs before the GPU sampler that reads its names.</summary>
    [Fact]
    public void Acquire_Gpu_SamplesProcessesBeforeGpu()
    {
        _api.RecordCalls = true;
        using var lease = _sut.Acquire(SystemMetricsDemand.Gpu | SystemMetricsDemand.Processes);

        AwaitTrue(() => _api.PdhOpenCalls >= 1);
        var log = _api.CallLog;

        Assert.True(Array.IndexOf(log, nameof(ISystemMetricsApi.QueryProcessInformation)) >= 0);
        Assert.True(
            Array.IndexOf(log, nameof(ISystemMetricsApi.QueryProcessInformation)) < Array.IndexOf(log, nameof(ISystemMetricsApi.PdhOpenQuery)),
            "ProcessSampler must run before GpuPdhSampler within a tick");
    }

    /// <summary>Disposing the last lease stops sampling (the thread sleeps) and clears the section.</summary>
    [Fact]
    public void DisposeLastLease_StopsSamplingAndClearsSection()
    {
        var lease = _sut.Acquire(SystemMetricsDemand.Cpu);
        AwaitTrue(() => _api.ProcessorPerformanceCalls >= 3);

        lease.Dispose();
        Thread.Sleep(100); // let an in-flight pass finish
        var calls = _api.ProcessorPerformanceCalls;
        Thread.Sleep(QuietPeriod);

        Assert.Equal(calls, _api.ProcessorPerformanceCalls);
        var snapshot = new SystemMetricsSnapshot();
        long version = 0;
        Assert.True(_sut.TryCopyLatest(snapshot, ref version));
        Assert.False(snapshot.HasCpu);
    }

    /// <summary>Leases are reference counted per section; a double Dispose releases only once.</summary>
    [Fact]
    public void Leases_AreReferenceCounted_AndDisposeIsIdempotent()
    {
        var first = _sut.Acquire(SystemMetricsDemand.Cpu);
        var second = _sut.Acquire(SystemMetricsDemand.Cpu | SystemMetricsDemand.Net);
        AwaitTrue(() => _api.InterfaceEntryCalls >= 2);

        first.Dispose();
        first.Dispose();

        var before = _api.ProcessorPerformanceCalls;
        AwaitTrue(() => _api.ProcessorPerformanceCalls >= before + 3); // still sampled for the second lease

        second.Dispose();
        Thread.Sleep(100);
        var calls = _api.ProcessorPerformanceCalls;
        var netCalls = _api.InterfaceEntryCalls;
        Thread.Sleep(QuietPeriod);

        Assert.Equal(calls, _api.ProcessorPerformanceCalls);
        Assert.Equal(netCalls, _api.InterfaceEntryCalls);
    }

    /// <summary>Dropping one section keeps the others running.</summary>
    [Fact]
    public void DisposeLease_OfOneSection_KeepsOtherSectionSampling()
    {
        var net = _sut.Acquire(SystemMetricsDemand.Net);
        using var cpu = _sut.Acquire(SystemMetricsDemand.Cpu);
        AwaitTrue(() => _api.InterfaceEntryCalls >= 2 && _api.ProcessorPerformanceCalls >= 2);

        net.Dispose();
        Thread.Sleep(100);
        var netCalls = _api.InterfaceEntryCalls;
        var cpuCalls = _api.ProcessorPerformanceCalls;

        AwaitTrue(() => _api.ProcessorPerformanceCalls >= cpuCalls + 3);
        Assert.Equal(netCalls, _api.InterfaceEntryCalls);
    }

    /// <summary>When nothing changed since the caller's version, TryCopyLatest reports false and leaves the target alone.</summary>
    [Fact]
    public void TryCopyLatest_SameVersion_ReturnsFalse()
    {
        var lease = _sut.Acquire(SystemMetricsDemand.Cpu);
        AwaitTrue(() => _api.ProcessorPerformanceCalls >= 3);
        lease.Dispose();
        Thread.Sleep(QuietPeriod); // sampling stopped: the published version no longer moves

        var snapshot = new SystemMetricsSnapshot();
        long version = 0;

        Assert.True(_sut.TryCopyLatest(snapshot, ref version));
        Assert.Equal(snapshot.Version, version);
        Assert.False(_sut.TryCopyLatest(snapshot, ref version));
    }

    /// <summary>A newer publication is copied and the caller's version moves forward.</summary>
    [Fact]
    public void TryCopyLatest_AfterNewPublication_ReturnsTrueAndAdvancesVersion()
    {
        using var lease = _sut.Acquire(SystemMetricsDemand.Cpu);
        var snapshot = new SystemMetricsSnapshot();
        long version = 0;
        AwaitTrue(() => _sut.TryCopyLatest(snapshot, ref version));
        var first = version;

        AwaitTrue(() => _sut.TryCopyLatest(snapshot, ref version));

        Assert.True(version > first);
    }

    /// <summary>The ping host of the most recent lease wins; releasing it brings the previous host back.</summary>
    [Fact]
    public void Acquire_PingHost_RecreatesSamplerWhenHostChanges()
    {
        using var first = _sut.Acquire(SystemMetricsDemand.Ping, "192.0.2.1");
        AwaitTrue(() => _api.IcmpCreateCalls == 1);

        var second = _sut.Acquire(SystemMetricsDemand.Ping, "192.0.2.2");
        AwaitTrue(() => _api.IcmpCreateCalls == 2);

        second.Dispose();
        AwaitTrue(() => _api.IcmpCreateCalls == 3);

        // Same host again: no recreation.
        using var again = _sut.Acquire(SystemMetricsDemand.Ping, "192.0.2.1");
        Thread.Sleep(QuietPeriod);
        Assert.Equal(3, _api.IcmpCreateCalls);
    }

    /// <summary>A lease without a host uses the default ping host (one sampler, no exception).</summary>
    [Fact]
    public void Acquire_PingWithoutHost_CreatesSamplerForDefaultHost()
    {
        using var lease = _sut.Acquire(SystemMetricsDemand.Ping, "   ");

        AwaitTrue(() => _api.IcmpCreateCalls == 1);
    }

    /// <summary>A sampler that throws is counted and logged once; sampling continues.</summary>
    [Fact]
    public void SamplerThrows_ThreadSurvivesAndKeepsSampling()
    {
        _api.ThrowFromProcessorPerformance(5);
        using var lease = _sut.Acquire(SystemMetricsDemand.Cpu);

        AwaitTrue(() => _api.ProcessorPerformanceCalls >= 12);

        Assert.Equal(5, _sut.SamplerFailures);
        _log.Verify(
            l => l.Error(It.IsAny<string>(), "SamplerFailed", It.IsAny<Exception?>(), It.IsAny<KeyValuePair<string, object?>[]>()),
            Times.Once());
        var snapshot = new SystemMetricsSnapshot();
        long version = 0;
        AwaitTrue(() => _sut.TryCopyLatest(snapshot, ref version) && snapshot.HasCpu);
    }

    /// <summary>WAN IP is requested from its source only while demanded, and published when it arrives.</summary>
    [Fact]
    public void Acquire_WanIp_StartsSourceOnlyWhileDemandedAndPublishesAddress()
    {
        Thread.Sleep(50);
        Assert.Equal(0, _wan.Starts);

        var lease = _sut.Acquire(SystemMetricsDemand.WanIp);
        AwaitTrue(() => _wan.IsStarted);
        _wan.Raise("203.0.113.7");

        var snapshot = new SystemMetricsSnapshot();
        long version = 0;
        AwaitTrue(() => _sut.TryCopyLatest(snapshot, ref version) && snapshot.HasWanIp);
        Assert.Equal("203.0.113.7", snapshot.WanIp);
        Assert.Equal(0, _api.TotalCalls); // no sampler involved

        lease.Dispose();
        AwaitTrue(() => !_wan.IsStarted);
        Assert.Equal(1, _wan.Starts);
        AwaitTrue(() => _sut.TryCopyLatest(snapshot, ref version) && !snapshot.HasWanIp);
    }

    /// <summary>Dispose stops the thread: no further native calls, later leases are inert, Dispose is idempotent.</summary>
    [Fact]
    public void Dispose_StopsSamplingAndMakesLeasesInert()
    {
        var lease = _sut.Acquire(SystemMetricsDemand.Cpu);
        AwaitTrue(() => _api.ProcessorPerformanceCalls >= 3);

        _sut.Dispose();
        var calls = _api.ProcessorPerformanceCalls;
        Thread.Sleep(QuietPeriod);

        Assert.Equal(calls, _api.ProcessorPerformanceCalls);
        _sut.Dispose();
        lease.Dispose();
        _sut.Acquire(SystemMetricsDemand.Cpu).Dispose();
        Thread.Sleep(50);
        Assert.Equal(calls, _api.ProcessorPerformanceCalls);
    }

    /// <summary>NetSequence advances only when the network sampler ran, not on publishes caused by other sections.</summary>
    [Fact]
    public void NetSequence_AdvancesOnlyWithNetworkSamples()
    {
        var snapshot = new SystemMetricsSnapshot();
        long version = 0;
        using (_sut.Acquire(SystemMetricsDemand.Cpu))
        {
            AwaitTrue(() => _sut.TryCopyLatest(snapshot, ref version) && snapshot.HasCpu && version >= 3);
            Assert.Equal(0, snapshot.NetSequence);
        }

        using var net = _sut.Acquire(SystemMetricsDemand.Net);
        AwaitTrue(() => _sut.TryCopyLatest(snapshot, ref version) && snapshot.NetSequence >= 3);
        Assert.True(snapshot.NetSequence <= version);
    }

    /// <summary>The service is disposed by the DI container: it can be disposed without ever having had a lease.</summary>
    [Fact]
    public void Dispose_WithoutLeases_DoesNotThrow()
    {
        var exception = Record.Exception(_sut.Dispose);

        Assert.Null(exception);
    }

    private static void AwaitTrue(Func<bool> condition)
    {
        Assert.True(SpinWait.SpinUntil(condition, WaitLimit), "condition was not met in time");
    }
}
