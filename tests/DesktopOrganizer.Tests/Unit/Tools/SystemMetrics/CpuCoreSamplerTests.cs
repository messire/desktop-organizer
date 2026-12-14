using DesktopOrganizer.Services.Models.SystemMetrics;
using DesktopOrganizer.Services.Tools.SystemMetrics;
using DesktopOrganizer.Tests.Fakes;

namespace DesktopOrganizer.Tests.Unit.Tools.SystemMetrics;

/// <summary>
/// Tests for <see cref="CpuCoreSampler"/> on <see cref="FakeSystemMetricsApi"/> (system-monitor plan §1.4).
/// </summary>
[Trait(UnitTests, nameof(DesktopOrganizer.Services))]
public class CpuCoreSamplerTests
{
    private readonly FakeSystemMetricsApi _api = new();

    /// <summary>The first successful query only primes the deltas.</summary>
    [Fact]
    public void Sample_FirstQuery_PrimesWithoutValue()
    {
        _api.Cores = [Core(idle: 100, kernel: 200, user: 0)];
        var sut = new CpuCoreSampler(_api);

        sut.Sample(0);

        Assert.False(sut.HasValue);
        Assert.Equal(1, sut.CoreCount);
        Assert.Equal(0, sut.TotalUsage);
    }

    /// <summary>Busy share = 1 - idle delta / (kernel + user) delta, per core and in total.</summary>
    [Fact]
    public void Sample_SecondQuery_ComputesPerCoreAndTotalLoad()
    {
        _api.Cores = [Core(100, 200, 0), Core(100, 200, 0)];
        var sut = new CpuCoreSampler(_api);
        sut.Sample(0);

        // core 0: 100 of 400 idle -> 75 % busy; core 1: 300 of 400 idle -> 25 % busy.
        _api.Cores = [Core(200, 600, 0), Core(400, 500, 100)];
        sut.Sample(1);

        Assert.True(sut.HasValue);
        Assert.Equal(0.75, sut.CoreUsage[0], 6);
        Assert.Equal(0.25, sut.CoreUsage[1], 6);
        Assert.Equal(0.5, sut.TotalUsage, 6);
    }

    /// <summary>A core that did not advance reports zero, not NaN.</summary>
    [Fact]
    public void Sample_NoTimeAdvance_ReportsZeroLoad()
    {
        _api.Cores = [Core(100, 200, 0)];
        var sut = new CpuCoreSampler(_api);
        sut.Sample(0);

        sut.Sample(1);

        Assert.True(sut.HasValue);
        Assert.Equal(0, sut.CoreUsage[0]);
        Assert.Equal(0, sut.TotalUsage);
    }

    /// <summary>A failed query drops the values and the priming; the next success primes again.</summary>
    [Fact]
    public void Sample_QueryFails_ClearsValueAndReprimes()
    {
        _api.Cores = [Core(0, 100, 0)];
        var sut = new CpuCoreSampler(_api);
        sut.Sample(0);
        _api.Cores = [Core(50, 200, 0)];
        sut.Sample(1);
        Assert.True(sut.HasValue);

        _api.CoreStatus = unchecked((int)0xC0000001);
        sut.Sample(2);
        Assert.False(sut.HasValue);
        Assert.Equal(1, sut.Failures);

        _api.CoreStatus = 0;
        sut.Sample(3);
        Assert.False(sut.HasValue);
        sut.Sample(4);
        Assert.True(sut.HasValue);
    }

    /// <summary>A changed processor count invalidates the deltas against the old cores.</summary>
    [Fact]
    public void Sample_CoreCountChanges_Reprimes()
    {
        _api.Cores = [Core(0, 100, 0)];
        var sut = new CpuCoreSampler(_api);
        sut.Sample(0);

        _api.Cores = [Core(10, 200, 0), Core(10, 200, 0)];
        sut.Sample(1);

        Assert.Equal(2, sut.CoreCount);
        Assert.False(sut.HasValue);
    }

    /// <summary>More than 64 processors are cut to one processor group.</summary>
    [Fact]
    public void Sample_MoreThanMaxCores_ReportsMaxCores()
    {
        _api.SetCoreCount(80);
        var sut = new CpuCoreSampler(_api);

        sut.Sample(0);

        Assert.Equal(CpuCoreSampler.MaxCores, sut.CoreCount);
    }

    private static ProcessorPerformanceInformation Core(long idle, long kernel, long user)
        => new() { IdleTime = idle, KernelTime = kernel, UserTime = user };
}
