using static SysmonProbe.NativeMethods;

namespace SysmonProbe.Measure;

/// <summary>
/// Point-in-time cost snapshot of the probe's own process: CPU time (GetProcessTimes), working set and private bytes
/// (K32GetProcessMemoryInfo with PROCESS_MEMORY_COUNTERS_EX), process-wide allocated bytes and GC counts.
/// Optionally the CPU time of the calling thread (GetThreadTimes) — used for the sampling thread.
/// Taking a snapshot does not allocate.
/// </summary>
internal readonly struct SelfCost
{
    public SelfCost(long processCpu100Ns, long threadCpu100Ns, long workingSet, long privateBytes, long allocatedBytes, int gc0, int gc1, int gc2, long timestamp)
    {
        this.ProcessCpu100Ns = processCpu100Ns;
        this.ThreadCpu100Ns = threadCpu100Ns;
        this.WorkingSet = workingSet;
        this.PrivateBytes = privateBytes;
        this.AllocatedBytes = allocatedBytes;
        this.Gc0 = gc0;
        this.Gc1 = gc1;
        this.Gc2 = gc2;
        this.Timestamp = timestamp;
    }

    public long ProcessCpu100Ns { get; }

    public long ThreadCpu100Ns { get; }

    public long WorkingSet { get; }

    public long PrivateBytes { get; }

    public long AllocatedBytes { get; }

    public int Gc0 { get; }

    public int Gc1 { get; }

    public int Gc2 { get; }

    public long Timestamp { get; }

    /// <summary>Takes a snapshot; must be called on the thread whose CPU time should be captured.</summary>
    public static unsafe SelfCost Capture()
    {
        long creation;
        long exit;
        long kernel;
        long user;
        long processCpu = GetProcessTimes(CurrentProcess, &creation, &exit, &kernel, &user) ? kernel + user : 0;
        long threadCpu = GetThreadTimes(CurrentThread, &creation, &exit, &kernel, &user) ? kernel + user : 0;

        var counters = default(ProcessMemoryCountersEx);
        counters.Cb = (uint)sizeof(ProcessMemoryCountersEx);
        _ = K32GetProcessMemoryInfo(CurrentProcess, &counters, counters.Cb);

        return new SelfCost(
            processCpu,
            threadCpu,
            (long)counters.WorkingSetSize,
            (long)counters.PrivateUsage,
            GC.GetTotalAllocatedBytes(false),
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2),
            System.Diagnostics.Stopwatch.GetTimestamp());
    }

    /// <summary>Machine-normalised CPU% (Task Manager style): Δcpu / (wall × logical cores).</summary>
    public static double CpuPercent(long cpu100Ns, double wallSeconds, int logicalCores) =>
        wallSeconds <= 0 ? 0 : cpu100Ns / (wallSeconds * 1e7 * logicalCores) * 100.0;
}
