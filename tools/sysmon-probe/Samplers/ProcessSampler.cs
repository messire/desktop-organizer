using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using SysmonProbe.Measure;
using static SysmonProbe.NativeMethods;

namespace SysmonProbe.Samplers;

/// <summary>
/// Process list from NtQuerySystemInformation(SystemProcessInformation) into one reused native buffer (grows ×2
/// on STATUS_INFO_LENGTH_MISMATCH). Per-process CPU deltas are keyed by (PID, CreateTime) in
/// <see cref="ProcessKeyMap"/>; top-10 CPU and top-10 RAM (private working set, as Task Manager's "Memory" column)
/// are selected with <see cref="TopList"/>. Image names are only pointers into the snapshot buffer; the winners'
/// names are copied into fixed char buffers. The optional <see cref="ForeignProcessCost"/> is fed from the same walk.
/// </summary>
internal sealed unsafe class ProcessSampler : ISampler
{
    public const int MaxProcesses = 4096;

    private readonly long[] lastCpu;
    private readonly long[] cpuDelta;
    private readonly long[] privateWorkingSet;
    private readonly nint[] namePtr;
    private readonly int[] nameLength;
    private readonly int[] liveSlots;
    private readonly ForeignProcessCost? foreign;
    private readonly int logicalCores;
    private byte* buffer;
    private uint bufferSize;
    private long lastTicks;
    private bool primed;
    private bool disposed;

    public ProcessSampler(int steadyCalls, int logicalCores, ForeignProcessCost? foreign)
    {
        this.Stats = new SamplerStats(steadyCalls);
        this.logicalCores = logicalCores;
        this.foreign = foreign;
        this.Map = new ProcessKeyMap(MaxProcesses);
        this.lastCpu = new long[MaxProcesses];
        this.cpuDelta = new long[MaxProcesses];
        this.privateWorkingSet = new long[MaxProcesses];
        this.namePtr = new nint[MaxProcesses];
        this.nameLength = new int[MaxProcesses];
        this.liveSlots = new int[MaxProcesses];
        this.bufferSize = 512 * 1024;
        this.buffer = (byte*)NativeMemory.Alloc(this.bufferSize);
    }

    public string Name => "proc";

    public int PeriodSeconds => 2;

    public bool ExcludedFromAllocationGate => false;

    public SamplerStats Stats { get; }

    public ProcessKeyMap Map { get; }

    public TopList TopCpu { get; } = new(10);

    public TopList TopRam { get; } = new(10);

    public int LiveCount { get; private set; }

    public int BufferGrowths { get; private set; }

    public long LastQueryFailures { get; private set; }

    public int LiveSlotAt(int index) => this.liveSlots[index];

    /// <summary>Gets the image name of a live slot; valid until the next <see cref="Sample"/>.</summary>
    public ReadOnlySpan<char> NameOf(int slot) => new((void*)this.namePtr[slot], this.nameLength[slot]);

    /// <summary>Linear search of the current snapshot by PID (used for ≤ 10 lookups per tick).</summary>
    public int FindSlotByPid(long pid)
    {
        for (var i = 0; i < this.LiveCount; i++)
        {
            var slot = this.liveSlots[i];
            if (this.Map.PidOf(slot) == pid)
            {
                return slot;
            }
        }

        return -1;
    }

    public void Sample(long nowTicks)
    {
        if (!this.Query())
        {
            // The previous snapshot is no longer trusted: drop every reference into it so that dependants
            // (GPU samplers, CopyNames) see an empty pass instead of stale slots.
            this.LastQueryFailures++;
            this.LiveCount = 0;
            this.TopCpu.Clear();
            this.TopRam.Clear();
            return;
        }

        var wall100Ns = this.primed ? (nowTicks - this.lastTicks) * 1e7 / Stopwatch.Frequency : 0;
        this.lastTicks = nowTicks;

        this.Map.BeginPass();
        this.foreign?.BeginTick();
        this.LiveCount = 0;
        uint offset = 0;
        while (true)
        {
            var p = (SystemProcessInformation*)(this.buffer + offset);
            var pid = (long)p->UniqueProcessId;
            var slot = this.Map.GetOrAdd(pid, p->CreateTime, out var added);
            if (slot >= 0)
            {
                var cpu = p->KernelTime + p->UserTime;
                this.cpuDelta[slot] = added ? 0 : Math.Max(0, cpu - this.lastCpu[slot]);
                this.lastCpu[slot] = cpu;
                this.privateWorkingSet[slot] = p->WorkingSetPrivateSize;
                this.namePtr[slot] = p->ImageName.Buffer;
                this.nameLength[slot] = p->ImageName.Length / 2;
                this.liveSlots[this.LiveCount++] = slot;

                if (this.foreign is not null && this.foreign.Matches(this.NameOf(slot)))
                {
                    this.foreign.Add(this.cpuDelta[slot], (long)p->WorkingSetSize, (long)p->PagefileUsage);
                }
            }

            if (p->NextEntryOffset == 0)
            {
                break;
            }

            offset += p->NextEntryOffset;
        }

        this.Map.EndPass();
        this.foreign?.EndTick();

        this.TopCpu.Clear();
        this.TopRam.Clear();
        var cpuScale = wall100Ns > 0 ? 1.0 / (wall100Ns * this.logicalCores) : 0;
        for (var i = 0; i < this.LiveCount; i++)
        {
            var slot = this.liveSlots[i];
            var pid = this.Map.PidOf(slot);
            if (pid == 0)
            {
                continue; // System Idle Process
            }

            if (this.primed)
            {
                this.TopCpu.Offer(this.cpuDelta[slot] * cpuScale, slot, pid);
            }

            this.TopRam.Offer(this.privateWorkingSet[slot], slot, pid);
        }

        this.CopyNames(this.TopCpu);
        this.CopyNames(this.TopRam);
        this.primed = true;
    }

    public void CopyNames(TopList list)
    {
        for (var i = 0; i < list.Count; i++)
        {
            var slot = list.TagAt(i);
            list.SetName(i, slot >= 0 ? this.NameOf(slot) : default);
        }
    }

    public void AppendValues(StringBuilder sb)
    {
        sb.Append("processes=").Append(this.LiveCount.ToString(CultureInfo.InvariantCulture))
          .Append(" buffer=").Append((this.bufferSize / 1024).ToString(CultureInfo.InvariantCulture)).Append("KB")
          .Append(" growths=").Append(this.BufferGrowths.ToString(CultureInfo.InvariantCulture))
          .Append(" overflow=").Append(this.Map.Overflow.ToString(CultureInfo.InvariantCulture))
          .Append(" failures=").Append(this.LastQueryFailures.ToString(CultureInfo.InvariantCulture))
          .AppendLine();
        sb.Append("             topCpu: ");
        this.TopCpu.Append(sb, "%", 100, "0.00");
        sb.AppendLine();
        sb.Append("             topRam: ");
        this.TopRam.Append(sb, "MB", 1.0 / (1024 * 1024), "0.0");
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        NativeMemory.Free(this.buffer);
        this.buffer = null;
    }

    private bool Query()
    {
        uint needed = 0;
        var status = NtQuerySystemInformation(SystemProcessInformationClass, this.buffer, this.bufferSize, &needed);
        if (status == StatusSuccess)
        {
            return true;
        }

        // Grow ×2 (at least to the reported size): the list can grow between the two calls. The current buffer
        // stays allocated until a call into the new one succeeds, because namePtr[] still points into it.
        var newSize = this.bufferSize;
        for (var attempt = 0; attempt < 8 && status == StatusInfoLengthMismatch; attempt++)
        {
            newSize *= 2;
            while (newSize < needed)
            {
                newSize *= 2;
            }

            var candidate = (byte*)NativeMemory.Alloc(newSize);
            needed = 0;
            status = NtQuerySystemInformation(SystemProcessInformationClass, candidate, newSize, &needed);
            if (status == StatusSuccess)
            {
                NativeMemory.Free(this.buffer);
                this.buffer = candidate;
                this.bufferSize = newSize;
                this.BufferGrowths++;
                return true;
            }

            NativeMemory.Free(candidate);
        }

        return false;
    }
}
