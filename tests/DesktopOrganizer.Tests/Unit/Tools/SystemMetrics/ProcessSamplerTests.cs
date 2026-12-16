using System.Diagnostics;
using DesktopOrganizer.Services.Tools.SystemMetrics;
using DesktopOrganizer.Tests.Fakes;

namespace DesktopOrganizer.Tests.Unit.Tools.SystemMetrics;

/// <summary>
/// Tests for <see cref="ProcessSampler"/> on <see cref="FakeSystemMetricsApi"/> (system-monitor plan §1.4): CPU
/// deltas keyed by (PID, CreateTime), top-10 selection, buffer growth and failure handling.
/// </summary>
[Trait(UnitTests, nameof(DesktopOrganizer.Services))]
public class ProcessSamplerTests
{
    // One wall-clock second per sample; 4 logical processors => 1e7 CPU ticks (one core-second) = 25 % of the machine.
    private const long OneCoreSecond = 10_000_000;
    private static readonly long Second = Stopwatch.Frequency;

    private readonly FakeSystemMetricsApi _api = new();

    /// <summary>The first pass has RAM but no CPU delta.</summary>
    [Fact]
    public void Sample_FirstPass_HasRamButNoCpuValue()
    {
        _api.Processes = [Proc(10, 1, "a.exe", ram: 100), Proc(11, 1, "b.exe", ram: 300)];
        using var sut = new ProcessSampler(_api);

        sut.Sample(0);

        Assert.False(sut.HasCpuValue);
        Assert.Equal(0, sut.TopCpu.Count);
        Assert.Equal(2, sut.TopRam.Count);
        Assert.Equal(11, sut.TopRam.PidAt(0));
        Assert.Equal("b.exe", sut.TopRam.NameAt(0).ToString());
    }

    /// <summary>Machine memory is total minus available physical memory, sampled with every pass.</summary>
    [Fact]
    public void Sample_ReportsMachineUsedPhysicalMemory()
    {
        _api.MemoryTotalBytes = 16UL << 30;
        _api.MemoryAvailableBytes = 4UL << 30;
        using var sut = new ProcessSampler(_api);
        Assert.False(sut.HasMemory);

        sut.Sample(0);

        Assert.True(sut.HasMemory);
        Assert.Equal(16L << 30, sut.MemoryTotalBytes);
        Assert.Equal(12L << 30, sut.MemoryUsedBytes);
        Assert.Equal(1, _api.PhysicalMemoryCalls);
    }

    /// <summary>A failing memory query leaves "no value" and recovers on the next pass.</summary>
    [Fact]
    public void Sample_MemoryQueryFails_HasNoMemoryUntilItRecovers()
    {
        _api.FailPhysicalMemory = true;
        using var sut = new ProcessSampler(_api);

        sut.Sample(0);

        Assert.False(sut.HasMemory);
        Assert.Equal(0, sut.MemoryTotalBytes);
        Assert.Equal(0, sut.MemoryUsedBytes);

        _api.FailPhysicalMemory = false;
        sut.Sample(Second);

        Assert.True(sut.HasMemory);
    }

    /// <summary>CPU share is the delta of kernel + user time over wall time and logical processors.</summary>
    [Fact]
    public void Sample_SecondPass_ReportsCpuShareOfMachine()
    {
        var a = Proc(10, 1, "a.exe");
        var b = Proc(11, 1, "b.exe");
        _api.Processes = [a, b];
        using var sut = new ProcessSampler(_api);
        sut.Sample(0);

        a.KernelTime += OneCoreSecond / 2;
        a.UserTime += OneCoreSecond / 2;
        b.UserTime += OneCoreSecond / 4;
        sut.Sample(Second);

        Assert.True(sut.HasCpuValue);
        Assert.Equal(10, sut.TopCpu.PidAt(0));
        Assert.Equal(0.25, sut.TopCpu.ValueAt(0), 6);
        Assert.Equal(11, sut.TopCpu.PidAt(1));
        Assert.Equal(0.0625, sut.TopCpu.ValueAt(1), 6);
    }

    /// <summary>A reused PID with a new CreateTime is a new process: it inherits no history, so no CPU "jump".</summary>
    [Fact]
    public void Sample_PidReusedWithNewCreateTime_DoesNotInheritHistory()
    {
        var old = Proc(10, 1, "old.exe");
        old.UserTime = 5 * OneCoreSecond;
        var steady = Proc(11, 1, "steady.exe");
        _api.Processes = [old, steady];
        using var sut = new ProcessSampler(_api);
        sut.Sample(0);

        // PID 10 now belongs to a different process whose cumulative time is far below the old one's, and one far above.
        var reused = Proc(10, 2, "new.exe");
        reused.UserTime = 100 * OneCoreSecond;
        steady.UserTime += OneCoreSecond / 10;
        _api.Processes = [reused, steady];
        sut.Sample(Second);

        Assert.Equal(11, sut.TopCpu.PidAt(0));
        var reusedIndex = IndexOfPid(sut, 10);
        Assert.Equal(0, sut.TopCpu.ValueAt(reusedIndex));
        Assert.Equal("new.exe", sut.TopCpu.NameAt(reusedIndex).ToString());
    }

    /// <summary>Only the ten biggest of many processes are kept, in descending order; the idle process is skipped.</summary>
    [Fact]
    public void Sample_MoreThanTenProcesses_KeepsTopTenDescending()
    {
        var list = new List<FakeSystemMetricsProcess> { Proc(0, 0, "Idle", ram: 1_000_000) };
        for (var i = 1; i <= 15; i++)
        {
            list.Add(Proc(i, 1, $"p{i}.exe", ram: i * 10));
        }

        _api.Processes = [.. list];
        using var sut = new ProcessSampler(_api);

        sut.Sample(0);

        Assert.Equal(ProcessSampler.TopCount, sut.TopRam.Count);
        Assert.Equal(15, sut.TopRam.PidAt(0));
        Assert.Equal(6, sut.TopRam.PidAt(9));
        for (var i = 1; i < sut.TopRam.Count; i++)
        {
            Assert.True(sut.TopRam.ValueAt(i - 1) >= sut.TopRam.ValueAt(i));
        }
    }

    /// <summary>Fewer than ten processes give a shorter list, and equal values keep snapshot order.</summary>
    [Fact]
    public void Sample_FewProcessesWithTies_ListsAllInSnapshotOrder()
    {
        _api.Processes = [Proc(10, 1, "a.exe", ram: 50), Proc(11, 1, "b.exe", ram: 50), Proc(12, 1, "c.exe", ram: 50)];
        using var sut = new ProcessSampler(_api);

        sut.Sample(0);

        Assert.Equal(3, sut.TopRam.Count);
        Assert.Equal(10, sut.TopRam.PidAt(0));
        Assert.Equal(11, sut.TopRam.PidAt(1));
        Assert.Equal(12, sut.TopRam.PidAt(2));
    }

    /// <summary>A snapshot larger than the buffer makes the sampler grow it and retry.</summary>
    [Fact]
    public void Sample_SnapshotLargerThanBuffer_GrowsBufferAndSucceeds()
    {
        _api.Processes = [Proc(10, 1, "a.exe", ram: 7)];
        _api.ProcessPaddingBytes = 600 * 1024;
        using var sut = new ProcessSampler(_api);
        var initial = sut.BufferSize;

        sut.Sample(0);

        Assert.True(sut.BufferSize > initial);
        Assert.Equal(1, sut.BufferGrowths);
        Assert.Equal(1, sut.TopRam.Count);
        Assert.Equal(0, sut.Failures);
    }

    /// <summary>A failed query publishes nothing; the next good pass recovers.</summary>
    [Fact]
    public void Sample_QueryFails_ClearsListsAndRecovers()
    {
        _api.Processes = [Proc(10, 1, "a.exe", ram: 7)];
        using var sut = new ProcessSampler(_api);
        sut.Sample(0);
        Assert.Equal(1, sut.TopRam.Count);

        _api.ProcessStatus = unchecked((int)0xC0000001);
        sut.Sample(Second);
        Assert.Equal(0, sut.TopRam.Count);
        Assert.Equal(0, sut.LiveCount);
        Assert.Equal(1, sut.Failures);

        _api.ProcessStatus = 0;
        sut.Sample(2 * Second);
        Assert.Equal(1, sut.TopRam.Count);
    }

    /// <summary>Names longer than the buffer are truncated, never overflowed.</summary>
    [Fact]
    public void Sample_VeryLongName_IsTruncated()
    {
        _api.Processes = [Proc(10, 1, new string('x', 200), ram: 7)];
        using var sut = new ProcessSampler(_api);

        sut.Sample(0);

        Assert.Equal(TopList.MaxNameLength, sut.TopRam.NameAt(0).Length);
    }

    private static int IndexOfPid(ProcessSampler sampler, long pid)
    {
        for (var i = 0; i < sampler.TopCpu.Count; i++)
        {
            if (sampler.TopCpu.PidAt(i) == pid)
            {
                return i;
            }
        }

        throw new InvalidOperationException($"pid {pid} is not in the top list");
    }

    private static FakeSystemMetricsProcess Proc(long pid, long createTime, string name, long ram = 0)
        => new(pid, createTime, name) { PrivateBytes = ram };
}
