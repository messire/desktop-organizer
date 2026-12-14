using DesktopOrganizer.Services.Tools.SystemMetrics;
using DesktopOrganizer.Tests.Fakes;

namespace DesktopOrganizer.Tests.Unit.Tools.SystemMetrics;

/// <summary>
/// Tests for <see cref="DiskSampler"/> on <see cref="FakeSystemMetricsApi"/> (system-monitor plan §1.4).
/// </summary>
[Trait(UnitTests, nameof(DesktopOrganizer.Services))]
public class DiskSamplerTests
{
    private readonly FakeSystemMetricsApi _api = new();

    /// <summary>Only fixed drives are listed, in letter order, with their sizes.</summary>
    [Fact]
    public void Sample_ListsFixedDrivesOnly()
    {
        _api.Drives =
        [
            new FakeSystemMetricsDrive('E', 2, 1, 2),
            new FakeSystemMetricsDrive('D', 3, 400, 1000),
            new FakeSystemMetricsDrive('C', 3, 100, 500),
        ];
        var sut = new DiskSampler(_api);

        sut.Sample(0);

        Assert.Equal(2, sut.DriveCount);
        Assert.Equal(new DiskSpace('C', true, 100, 500), sut.GetDrive(0));
        Assert.Equal(new DiskSpace('D', true, 400, 1000), sut.GetDrive(1));
    }

    /// <summary>A drive whose query fails is "not available", not an exception, and recovers on the next pass.</summary>
    [Fact]
    public void Sample_QueryFails_ReportsNotAvailableThenRecovers()
    {
        var d = new FakeSystemMetricsDrive('D', 3, 400, 1000) { QuerySucceeds = false };
        _api.Drives = [new FakeSystemMetricsDrive('C', 3, 100, 500), d];
        var sut = new DiskSampler(_api);

        sut.Sample(0);

        Assert.True(sut.GetDrive(0).IsAvailable);
        Assert.False(sut.GetDrive(1).IsAvailable);
        Assert.Equal('D', sut.GetDrive(1).Letter);

        d.QuerySucceeds = true;
        sut.Sample(1);
        Assert.True(sut.GetDrive(1).IsAvailable);
    }

    /// <summary>The fixed-drive set is re-detected only when the logical-drive mask changes.</summary>
    [Fact]
    public void Sample_MaskChanges_RedetectsDrives()
    {
        _api.Drives = [new FakeSystemMetricsDrive('C', 3, 100, 500)];
        var sut = new DiskSampler(_api);
        sut.Sample(0);
        Assert.Equal(1, sut.DriveCount);

        _api.Drives = [new FakeSystemMetricsDrive('C', 3, 100, 500), new FakeSystemMetricsDrive('D', 3, 1, 2)];
        sut.Sample(1);

        Assert.Equal(2, sut.DriveCount);
    }

    /// <summary>No drives at all is a valid, empty result.</summary>
    [Fact]
    public void Sample_NoDrives_HasZeroCount()
    {
        var sut = new DiskSampler(_api);

        sut.Sample(0);

        Assert.Equal(0, sut.DriveCount);
    }
}
