using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using static SysmonProbe.NativeMethods;

namespace SysmonProbe.Samplers;

/// <summary>
/// GPU per process via D3DKMTQueryStatistics(QUERYSTATISTICS_PROCESS_NODE) for every process × adapter × node.
/// Utilisation of a process = max over nodes of Δ RunningTime / Δ wall (what Task Manager's GPU column shows).
/// Process handles (PROCESS_QUERY_LIMITED_INFORMATION) are opened once per process instance and cached by the
/// <see cref="ProcessSampler"/> slot (slot reuse is detected through <see cref="ProcessKeyMap.Stamp"/>); protected
/// processes that cannot be opened are skipped (GPU = 0) and not retried. Requires the process sampler to run
/// in the same tick before this sampler (it is registered before it).
/// </summary>
internal sealed unsafe class GpuD3dkmtSampler : ISampler
{
    private const int MaxTotalNodes = 64;

    /// <summary>
    /// Allocation size of the query buffer: zeroed slack beyond the 0x328-byte D3DKMT_QUERYSTATISTICS that is passed,
    /// so a newer/larger kernel-side layout cannot write past our allocation.
    /// </summary>
    private const int QueryBufferSize = 0x400;

    private readonly ProcessSampler processes;
    private readonly int adapterCount;
    private readonly uint[] luidLow;
    private readonly int[] luidHigh;
    private readonly int[] nodeCount;
    private readonly int totalNodes;
    private readonly nint[] handles;
    private readonly long[] handleStamp;
    private readonly byte[] handleState; // 0 = none, 1 = open, 2 = OpenProcess failed
    private readonly long[] lastRunning;
    private readonly byte* query;
    private long lastTicks;
    private bool primed;
    private bool disposed;

    public GpuD3dkmtSampler(int steadyCalls, ProcessSampler processes)
    {
        this.Stats = new SamplerStats(steadyCalls);
        this.processes = processes;
        this.query = (byte*)NativeMemory.AllocZeroed(QueryBufferSize);

        var enumArgs = default(D3dkmtEnumAdapters2);
        var status = D3DKMTEnumAdapters2(&enumArgs);
        if (status != StatusSuccess)
        {
            this.InitError = "D3DKMTEnumAdapters2(count) failed: 0x" + status.ToString("X8", CultureInfo.InvariantCulture);
        }

        var count = (int)enumArgs.NumAdapters;
        this.luidLow = new uint[count];
        this.luidHigh = new int[count];
        this.nodeCount = new int[count];
        if (count > 0)
        {
            var infos = new D3dkmtAdapterInfo[count];
            fixed (D3dkmtAdapterInfo* pInfos = infos)
            {
                enumArgs.Adapters = pInfos;
                status = D3DKMTEnumAdapters2(&enumArgs);
            }

            if (status != StatusSuccess)
            {
                this.InitError = "D3DKMTEnumAdapters2(list) failed: 0x" + status.ToString("X8", CultureInfo.InvariantCulture);
                count = 0;
            }

            count = Math.Min(count, (int)enumArgs.NumAdapters);
            for (var a = 0; a < count; a++)
            {
                this.luidLow[a] = infos[a].LuidLow;
                this.luidHigh[a] = infos[a].LuidHigh;

                var close = new D3dkmtCloseAdapter { HAdapter = infos[a].HAdapter };
                _ = D3DKMTCloseAdapter(&close);

                // QUERYSTATISTICS_ADAPTER: result = { ULONG NbSegments; ULONG NodeCount; ... }.
                this.PrepareQuery(D3dkmtQueryStatisticsAdapter, a, 0, 0);
                status = D3DKMTQueryStatistics(this.query);
                if (status == StatusSuccess)
                {
                    this.nodeCount[a] = *(int*)(this.query + D3dkmtQsResultOffset + 4);
                }
            }
        }

        this.adapterCount = count;
        var nodes = 0;
        for (var a = 0; a < count; a++)
        {
            this.nodeCount[a] = Math.Clamp(this.nodeCount[a], 0, MaxTotalNodes - nodes);
            nodes += this.nodeCount[a];
        }

        this.totalNodes = nodes;
        this.handles = new nint[ProcessSampler.MaxProcesses];
        this.handleStamp = new long[ProcessSampler.MaxProcesses];
        this.handleState = new byte[ProcessSampler.MaxProcesses];
        this.lastRunning = new long[ProcessSampler.MaxProcesses * Math.Max(nodes, 1)];
        if (count > 0 && nodes == 0 && this.InitError is null)
        {
            this.InitError = "QUERYSTATISTICS_ADAPTER returned 0 nodes (layout mismatch?)";
        }
    }

    public string Name => "gpu-d3dkmt";

    public int PeriodSeconds => 2;

    public bool ExcludedFromAllocationGate => false;

    public SamplerStats Stats { get; }

    public bool Enabled { get; set; } = true;

    public string? InitError { get; }

    public TopList TopGpu { get; } = new(10);

    public long OpenFailures { get; private set; }

    public long QueryFailures { get; private set; }

    public long QueryCalls { get; private set; }

    public long PidReuseRejects { get; private set; }

    public void Sample(long nowTicks)
    {
        var wall100Ns = this.primed ? (nowTicks - this.lastTicks) * 1e7 / Stopwatch.Frequency : 0;
        this.lastTicks = nowTicks;
        var map = this.processes.Map;
        this.TopGpu.Clear();

        for (var i = 0; i < this.processes.LiveCount; i++)
        {
            var slot = this.processes.LiveSlotAt(i);
            var stamp = map.Stamp(slot);
            if (this.handleStamp[slot] != stamp)
            {
                this.CloseSlot(slot);
                this.handleStamp[slot] = stamp;
                var pid = map.PidOf(slot);
                var h = pid == 0 ? 0 : OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
                if (h != 0 && !IsSameInstance(h, map.CreateTimeOf(slot)))
                {
                    // The PID was reused between the snapshot and OpenProcess: the handle belongs to another process.
                    _ = CloseHandle(h);
                    h = 0;
                    this.PidReuseRejects++;
                }

                this.handles[slot] = h;
                this.handleState[slot] = h != 0 ? (byte)1 : (byte)2;
                if (h == 0)
                {
                    this.OpenFailures++;
                }

                new Span<long>(this.lastRunning, slot * Math.Max(this.totalNodes, 1), Math.Max(this.totalNodes, 1)).Fill(-1);
            }

            if (this.handleState[slot] != 1)
            {
                continue;
            }

            var best = 0.0;
            var baseIndex = slot * this.totalNodes;
            var nodeIndex = 0;
            for (var a = 0; a < this.adapterCount; a++)
            {
                for (var n = 0; n < this.nodeCount[a]; n++, nodeIndex++)
                {
                    this.PrepareQuery(D3dkmtQueryStatisticsProcessNode, a, this.handles[slot], (uint)n);
                    this.QueryCalls++;
                    if (D3DKMTQueryStatistics(this.query) != StatusSuccess)
                    {
                        this.QueryFailures++;
                        continue;
                    }

                    // PROCESS_NODE result: { LARGE_INTEGER RunningTime; ULONG ContextSwitch; ... }.
                    var running = *(long*)(this.query + D3dkmtQsResultOffset);
                    var last = this.lastRunning[baseIndex + nodeIndex];
                    this.lastRunning[baseIndex + nodeIndex] = running;
                    if (last >= 0 && wall100Ns > 0 && running >= last)
                    {
                        var util = (running - last) / wall100Ns;
                        if (util > best)
                        {
                            best = util;
                        }
                    }
                }
            }

            if (best > 0)
            {
                this.TopGpu.Offer(best, slot, map.PidOf(slot));
            }
        }

        // Close handles of processes that disappeared since the last pass.
        for (var slot = 0; slot < this.handleState.Length; slot++)
        {
            if (this.handleState[slot] != 0 && (!map.IsLive(slot) || map.Stamp(slot) != this.handleStamp[slot]))
            {
                this.CloseSlot(slot);
                this.handleStamp[slot] = 0;
            }
        }

        this.processes.CopyNames(this.TopGpu);
        this.primed = true;
    }

    public void AppendValues(StringBuilder sb)
    {
        if (this.InitError is not null)
        {
            sb.Append("INIT ERROR: ").Append(this.InitError).Append("; ");
        }

        sb.Append("adapters=").Append(this.adapterCount.ToString(CultureInfo.InvariantCulture))
          .Append(" nodes=").Append(this.totalNodes.ToString(CultureInfo.InvariantCulture))
          .Append(" queries=").Append(this.QueryCalls.ToString(CultureInfo.InvariantCulture))
          .Append(" queryFail=").Append(this.QueryFailures.ToString(CultureInfo.InvariantCulture))
          .Append(" openFail=").Append(this.OpenFailures.ToString(CultureInfo.InvariantCulture))
          .Append(" pidReuse=").Append(this.PidReuseRejects.ToString(CultureInfo.InvariantCulture))
          .AppendLine();
        sb.Append("             topGpu: ");
        this.TopGpu.Append(sb, "%", 100, "0.0");
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        for (var slot = 0; slot < this.handleState.Length; slot++)
        {
            this.CloseSlot(slot);
        }

        NativeMemory.Free(this.query);
    }

    private static bool IsSameInstance(nint process, long expectedCreateTime)
    {
        long creation, exit, kernel, user;
        return GetProcessTimes(process, &creation, &exit, &kernel, &user) && creation == expectedCreateTime;
    }

    private void CloseSlot(int slot)
    {
        if (this.handleState[slot] == 1)
        {
            _ = CloseHandle(this.handles[slot]);
        }

        this.handles[slot] = 0;
        this.handleState[slot] = 0;
    }

    private void PrepareQuery(uint type, int adapter, nint process, uint nodeId)
    {
        new Span<byte>(this.query, QueryBufferSize).Clear();
        *(uint*)this.query = type;
        *(uint*)(this.query + 4) = this.luidLow[adapter];
        *(int*)(this.query + 8) = this.luidHigh[adapter];
        *(nint*)(this.query + D3dkmtQsProcessOffset) = process;
        *(uint*)(this.query + D3dkmtQsQueryOffset) = nodeId;
    }
}
