using System.Diagnostics;
using DesktopOrganizer.Services.Models.SystemMetrics;
using DesktopOrganizer.Services.Tools.SystemMetrics;
using DesktopOrganizer.Tests.Fakes;

namespace DesktopOrganizer.Tests.Unit.Tools.SystemMetrics;

/// <summary>
/// Tests for <see cref="NetSampler"/> on <see cref="FakeSystemMetricsApi"/> (system-monitor plan §1.4).
/// </summary>
[Trait(UnitTests, nameof(DesktopOrganizer.Services))]
public class NetSamplerTests
{
    private static readonly long Second = Stopwatch.Frequency;

    private readonly FakeSystemMetricsApi _api = new();

    /// <summary>Rates are octet deltas over elapsed time, summed over the selected interfaces; the first pass only primes.</summary>
    [Fact]
    public void Sample_TwoPasses_ReportsRatesPerSecond()
    {
        _api.Interfaces = [Nic(1, in_: 1000, out_: 500), Nic(2, in_: 0, out_: 0)];
        var sut = new NetSampler(_api);
        sut.Sample(0);
        Assert.False(sut.Latest.HasValue);

        _api.Interfaces[0].InOctets += 4000;
        _api.Interfaces[0].OutOctets += 1000;
        _api.Interfaces[1].InOctets += 2000;
        sut.Sample(2 * Second);

        Assert.True(sut.Latest.HasValue);
        Assert.Equal(2, sut.Latest.InterfaceCount);
        Assert.Equal(3000, sut.Latest.DownBytesPerSecond, 3);
        Assert.Equal(500, sut.Latest.UpBytesPerSecond, 3);
    }

    /// <summary>Loopback, filter and down interfaces are not selected.</summary>
    [Fact]
    public void Sample_OnlyActiveHardwareInterfacesAreSelected()
    {
        var loopback = Nic(1, 0, 0);
        loopback.Type = NetworkInterfaceRow.TypeSoftwareLoopback;
        var filter = Nic(2, 0, 0);
        filter.Flags = NetworkInterfaceRow.FlagHardwareInterface | NetworkInterfaceRow.FlagFilterInterface;
        var down = Nic(3, 0, 0);
        down.OperStatus = 2;
        _api.Interfaces = [loopback, filter, down, Nic(4, 0, 0)];
        var sut = new NetSampler(_api);

        sut.Sample(0);
        sut.Sample(Second);

        Assert.Equal(1, sut.Latest.InterfaceCount);
        Assert.Equal(2, _api.InterfaceEntryCalls); // one interface x two passes
    }

    /// <summary>A counter that went backwards (wrap/reset) contributes zero for that pass instead of a huge rate.</summary>
    [Fact]
    public void Sample_CounterGoesBackwards_ContributesZero()
    {
        _api.Interfaces = [Nic(1, in_: 10_000, out_: 10_000)];
        var sut = new NetSampler(_api);
        sut.Sample(0);

        _api.Interfaces[0].InOctets = 100;
        _api.Interfaces[0].OutOctets = 100;
        sut.Sample(Second);

        Assert.True(sut.Latest.HasValue);
        Assert.Equal(0, sut.Latest.DownBytesPerSecond);
        Assert.Equal(0, sut.Latest.UpBytesPerSecond);
    }

    /// <summary>The interface table is rescanned only once a minute; entries are read every pass.</summary>
    [Fact]
    public void Sample_WithinRescanInterval_ReadsTableOnce()
    {
        _api.Interfaces = [Nic(1, 0, 0)];
        var sut = new NetSampler(_api);

        for (var i = 0; i < 10; i++)
        {
            sut.Sample(i * Second);
        }

        Assert.Equal(1, sut.Rescans);
        Assert.Equal(10, _api.InterfaceEntryCalls);

        sut.Sample(61 * Second);
        Assert.Equal(2, sut.Rescans);
    }

    /// <summary>A failing entry query loses that interface's priming and brings the rescan forward.</summary>
    [Fact]
    public void Sample_EntryQueryFails_CountsFailureAndHasNoValue()
    {
        _api.Interfaces = [Nic(1, 0, 0)];
        var sut = new NetSampler(_api);
        sut.Sample(0);

        _api.FailInterfaceEntries = true;
        sut.Sample(Second);

        Assert.Equal(1, sut.EntryFailures);
        Assert.False(sut.Latest.HasValue);
    }

    private static NetworkInterfaceRow Nic(ulong luid, ulong in_, ulong out_) => new()
    {
        InterfaceLuid = luid,
        Type = 6,
        OperStatus = NetworkInterfaceRow.OperStatusUp,
        Flags = NetworkInterfaceRow.FlagHardwareInterface,
        InOctets = in_,
        OutOctets = out_,
    };
}
