using System.Diagnostics;
using DesktopOrganizer.Services.Models.SystemMetrics;
using DesktopOrganizer.Services.Tools.SystemMetrics;
using DesktopOrganizer.Tests.Fakes;

namespace DesktopOrganizer.Tests.Unit.Tools.SystemMetrics;

/// <summary>
/// Steady-state allocation checks (system-monitor plan §1.4): after a warm-up, 100 passes of the CPU, process, net
/// and disk samplers on <see cref="FakeSystemMetricsApi"/> allocate nothing on the calling thread.
/// </summary>
[Trait(UnitTests, nameof(DesktopOrganizer.Services))]
public class SystemMetricsSamplerAllocationTests
{
    private const int WarmUpPasses = 5;
    private const int MeasuredPasses = 100;

    private readonly FakeSystemMetricsApi _api = new();

    /// <summary>CPU sampler.</summary>
    [Fact]
    public void CpuCoreSampler_SteadyState_AllocatesNothing()
    {
        _api.SetCoreCount(16);
        _api.AutoIdleStep = 60;
        _api.AutoKernelStep = 100;
        var sut = new CpuCoreSampler(_api);

        Assert.Equal(0, MeasureAllocatedBytes(sut));
        Assert.True(sut.HasValue);
    }

    /// <summary>Process sampler with a few hundred processes, a reused PID and changing values.</summary>
    [Fact]
    public void ProcessSampler_SteadyState_AllocatesNothing()
    {
        var processes = new FakeSystemMetricsProcess[300];
        for (var i = 0; i < processes.Length; i++)
        {
            processes[i] = new FakeSystemMetricsProcess(4 + (i * 4), 1, $"process{i}.exe") { PrivateBytes = 1000 + i };
        }

        _api.Processes = processes;
        using var sut = new ProcessSampler(_api);

        Assert.Equal(0, MeasureAllocatedBytes(sut, () => AdvanceProcesses(processes)));
        Assert.True(sut.HasCpuValue);
        Assert.Equal(ProcessSampler.TopCount, sut.TopCpu.Count);
        Assert.True(sut.HasMemory);
    }

    /// <summary>Network sampler, including the periodic interface-table rescan.</summary>
    [Fact]
    public void NetSampler_SteadyState_AllocatesNothing()
    {
        _api.Interfaces =
        [
            new NetworkInterfaceRow { InterfaceLuid = 1, Type = 6, OperStatus = NetworkInterfaceRow.OperStatusUp, Flags = NetworkInterfaceRow.FlagHardwareInterface },
            new NetworkInterfaceRow { InterfaceLuid = 2, Type = 71, OperStatus = NetworkInterfaceRow.OperStatusUp, Flags = NetworkInterfaceRow.FlagHardwareInterface },
        ];
        _api.AutoOctetStep = 1500;
        var sut = new NetSampler(_api);

        // 2 s per pass: the 60 s rescan interval elapses inside the measured window.
        Assert.Equal(0, MeasureAllocatedBytes(sut, secondsPerPass: 2));
        Assert.True(sut.Latest.HasValue);
        Assert.True(sut.Rescans > 1);
    }

    /// <summary>Disk sampler.</summary>
    [Fact]
    public void DiskSampler_SteadyState_AllocatesNothing()
    {
        _api.Drives = [new FakeSystemMetricsDrive('C', 3, 100, 500), new FakeSystemMetricsDrive('D', 3, 1, 2)];
        var sut = new DiskSampler(_api);

        Assert.Equal(0, MeasureAllocatedBytes(sut));
        Assert.Equal(2, sut.DriveCount);
    }

    private static void AdvanceProcesses(FakeSystemMetricsProcess[] processes)
    {
        for (var i = 0; i < processes.Length; i++)
        {
            processes[i].UserTime += 1000L * (i + 1);
            processes[i].PrivateBytes += i % 7;
        }
    }

    private static long MeasureAllocatedBytes(ISystemMetricsSampler sampler, Action? beforeEachPass = null, long secondsPerPass = 1)
    {
        var step = secondsPerPass * Stopwatch.Frequency;
        long timestamp = 0;
        for (var i = 0; i < WarmUpPasses; i++)
        {
            beforeEachPass?.Invoke();
            sampler.Sample(timestamp);
            timestamp += step;
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < MeasuredPasses; i++)
        {
            beforeEachPass?.Invoke();
            sampler.Sample(timestamp);
            timestamp += step;
        }

        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}
