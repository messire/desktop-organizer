using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.Tests.Unit.Services;

/// <summary>
/// Tests for <see cref="SystemMetricsSnapshot"/> and <see cref="SystemMetricsTopList"/>: copy fidelity,
/// allocation-free copying and name-string caching.
/// </summary>
[Trait(UnitTests, nameof(DesktopOrganizer.Services))]
public class SystemMetricsSnapshotTests
{
    /// <summary>CopyFrom reproduces every section of the source.</summary>
    [Fact]
    public void CopyFrom_CopiesEverySection()
    {
        var source = Filled();
        var target = new SystemMetricsSnapshot();

        target.CopyFrom(source);

        Assert.Equal(7, target.Version);
        Assert.True(target.HasCpu);
        Assert.Equal(64, target.CoreCount);
        Assert.Equal(0.5, target.TotalCpuUsage);
        Assert.Equal(0.63, target.CoreUsage[63]);
        Assert.True(target.HasTopCpu);
        Assert.Equal(10, target.TopCpu.Count);
        Assert.Equal(9, target.TopCpu.PidAt(9));
        Assert.Equal("process9.exe", target.TopCpu.NameAt(9));
        Assert.True(target.HasMemory);
        Assert.Equal(16000, target.MemoryTotalBytes);
        Assert.Equal(13200, target.MemoryUsedBytes);
        Assert.True(target.HasTopRam);
        Assert.Equal(2, target.TopRam.Count);
        Assert.Equal(2048, target.TopRam.ValueAt(1));
        Assert.False(target.HasTopGpu);
        Assert.Equal(0, target.TopGpu.Count);
        Assert.True(target.HasNet);
        Assert.Equal(1234.5, target.NetDownBytesPerSecond);
        Assert.Equal(67.5, target.NetUpBytesPerSecond);
        Assert.Equal(42, target.NetSequence);
        Assert.True(target.HasDisks);
        Assert.Equal(2, target.DiskCount);
        Assert.Equal(new SystemMetricsDiskInfo('D', false, 0, 0), target.GetDisk(1));
        Assert.True(target.HasLanIp);
        Assert.Equal(0x0100A8C0u, target.LanAddress);
        Assert.Equal("192.168.0.1", target.LanIp);
        Assert.True(target.HasWanIp);
        Assert.Equal("203.0.113.7", target.WanIp);
        Assert.True(target.HasPing);
        Assert.Equal(SystemMetricsPingStatus.Reply, target.PingStatus);
        Assert.Equal(23, target.PingRoundTripMs);
    }

    /// <summary>Copying an emptier source replaces (not merges) what the target held.</summary>
    [Fact]
    public void CopyFrom_EmptierSource_OverwritesTarget()
    {
        var target = new SystemMetricsSnapshot();
        target.CopyFrom(Filled());

        target.CopyFrom(new SystemMetricsSnapshot());

        Assert.False(target.HasCpu);
        Assert.Equal(0, target.CoreCount);
        Assert.False(target.HasTopCpu);
        Assert.False(target.HasMemory);
        Assert.Equal(0, target.MemoryUsedBytes);
        Assert.Equal(0, target.TopCpu.Count);
        Assert.False(target.HasDisks);
        Assert.Equal(0, target.DiskCount);
        Assert.False(target.HasLanIp);
        Assert.Null(target.LanIp);
        Assert.False(target.HasWanIp);
        Assert.Null(target.WanIp);
        Assert.False(target.HasPing);
        Assert.Equal(-1, target.PingRoundTripMs);
        Assert.Equal(0, target.Version);
    }

    /// <summary>Steady-state copying (same names, changing values) allocates nothing.</summary>
    [Fact]
    public void CopyFrom_SteadyState_AllocatesNothing()
    {
        var source = Filled();
        var target = new SystemMetricsSnapshot();
        for (var i = 0; i < 5; i++)
        {
            target.CopyFrom(source);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            source.SetNet(true, i, i);
            target.CopyFrom(source);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    /// <summary>A name string is created once and reused for the same text, also after the list was re-ordered.</summary>
    [Fact]
    public void TopList_NameAt_ReusesStringsForSameText()
    {
        var list = new SystemMetricsTopList(3);
        list.Add(3, 1, "alpha.exe");
        list.Add(2, 2, "beta.exe");
        var alpha = list.NameAt(0);
        var beta = list.NameAt(1);
        Assert.Same(alpha, list.NameAt(0));

        // Re-ordered: the same texts come back at other positions.
        list.Clear();
        list.Add(3, 2, "beta.exe");
        list.Add(2, 1, "alpha.exe");

        Assert.Same(beta, list.NameAt(0));
        Assert.Same(alpha, list.NameAt(1));
    }

    /// <summary>Copying a list keeps the target's own string for an unchanged name.</summary>
    [Fact]
    public void TopList_CopyFrom_UnchangedNameKeepsCachedString()
    {
        var source = new SystemMetricsTopList(2);
        source.Add(1, 1, "alpha.exe");
        var target = new SystemMetricsTopList(2);
        target.CopyFrom(source);
        var cached = target.NameAt(0);

        source.Clear();
        source.Add(5, 1, "alpha.exe");
        target.CopyFrom(source);

        Assert.Same(cached, target.NameAt(0));
        Assert.Equal(5, target.ValueAt(0));
    }

    /// <summary>Over-long names are truncated and entries beyond the capacity are ignored.</summary>
    [Fact]
    public void TopList_Add_TruncatesNamesAndIgnoresOverflow()
    {
        var list = new SystemMetricsTopList(1);

        list.Add(1, 1, new string('x', 200));
        list.Add(2, 2, "ignored");

        Assert.Equal(1, list.Count);
        Assert.Equal(SystemMetricsTopList.MaxNameLength, list.NameAt(0).Length);
        Assert.Equal(SystemMetricsTopList.MaxNameLength, list.NameSpanAt(0).Length);
    }

    /// <summary>Indexes outside the filled range are rejected.</summary>
    [Fact]
    public void TopList_IndexOutsideCount_Throws()
    {
        var list = new SystemMetricsTopList(2);
        list.Add(1, 1, "a");

        Assert.Throws<ArgumentOutOfRangeException>(() => list.ValueAt(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => list.NameAt(-1));
    }

    private static SystemMetricsSnapshot Filled()
    {
        var s = new SystemMetricsSnapshot();
        var cores = new double[64];
        for (var i = 0; i < cores.Length; i++)
        {
            cores[i] = i / 100.0;
        }

        s.SetCpu(true, 0.5, cores);
        s.HasTopCpu = true;
        for (var i = 0; i < 10; i++)
        {
            s.TopCpu.Add(1.0 - (i / 10.0), i, $"process{i}.exe");
        }

        s.SetMemory(true, 16000, 13200);
        s.HasTopRam = true;
        s.TopRam.Add(4096, 100, "big.exe");
        s.TopRam.Add(2048, 101, "medium.exe");
        s.SetNet(true, 1234.5, 67.5);
        s.NetSequence = 42;
        s.SetDisks(
        [
            new SystemMetricsDiskInfo('C', true, 10, 20),
            new SystemMetricsDiskInfo('D', false, 0, 0),
        ]);
        s.SetLan(true, 0x0100A8C0u, "192.168.0.1");
        s.SetWan("203.0.113.7");
        s.SetPing(true, SystemMetricsPingStatus.Reply, 23);
        s.Version = 7;
        return s;
    }
}
