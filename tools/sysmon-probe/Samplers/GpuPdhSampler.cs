using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using static SysmonProbe.NativeMethods;

namespace SysmonProbe.Samplers;

/// <summary>
/// GPU per process via PDH <c>\GPU Engine(*)\Utilization Percentage</c>. Instance names look like
/// <c>pid_1234_luid_0x…_phys_0_eng_3_engtype_3D</c>; the value of a process is the max over its engine instances
/// (comparable to the D3DKMT "max over nodes"). The formatted array goes into one reused native buffer (grows on
/// PDH_MORE_DATA); per-PID aggregation uses a fixed open-addressing table cleared every tick.
/// </summary>
internal sealed unsafe class GpuPdhSampler : ISampler
{
    private const string CounterPath = @"\GPU Engine(*)\Utilization Percentage";
    private const int PidTableSize = 8192; // power of two, ≥ 2 × MaxProcesses

    private readonly ProcessSampler processes;
    private readonly nint query;
    private readonly nint counter;
    private readonly long[] pidKeys = new long[PidTableSize];
    private readonly double[] pidValues = new double[PidTableSize];
    private readonly int[] usedBuckets = new int[PidTableSize];
    private int usedCount;
    private byte* buffer;
    private uint bufferSize;
    private bool disposed;

    public GpuPdhSampler(int steadyCalls, ProcessSampler processes)
    {
        this.Stats = new SamplerStats(steadyCalls);
        this.processes = processes;
        Array.Fill(this.pidKeys, -1);
        this.bufferSize = 256 * 1024;
        this.buffer = (byte*)NativeMemory.Alloc(this.bufferSize);

        nint q = 0;
        nint c = 0;
        var status = PdhOpenQueryW(null, 0, &q);
        if (status == 0)
        {
            status = PdhAddEnglishCounterW(q, CounterPath, 0, &c);
        }

        if (status == 0)
        {
            status = PdhCollectQueryData(q);
        }

        if (status != 0)
        {
            this.InitError = "PDH init failed: 0x" + status.ToString("X8", CultureInfo.InvariantCulture);
        }

        this.query = q;
        this.counter = c;
    }

    public string Name => "gpu-pdh";

    public int PeriodSeconds => 2;

    public bool ExcludedFromAllocationGate => false;

    public SamplerStats Stats { get; }

    public bool Enabled { get; set; } = true;

    public string? InitError { get; }

    public TopList TopGpu { get; } = new(10);

    public int LastInstances { get; private set; }

    public long Failures { get; private set; }

    public int BufferGrowths { get; private set; }

    public void Sample(long nowTicks)
    {
        if (this.counter == 0 || PdhCollectQueryData(this.query) != 0)
        {
            this.Failures++;
            return;
        }

        uint items = 0;
        int status;
        while (true)
        {
            var size = this.bufferSize;
            status = PdhGetFormattedCounterArrayW(this.counter, PdhFmtDouble | PdhFmtNoCap100, &size, &items, this.buffer);
            if (status != PdhMoreData)
            {
                break;
            }

            var newSize = this.bufferSize * 2;
            while (newSize < size)
            {
                newSize *= 2;
            }

            NativeMemory.Free(this.buffer);
            this.buffer = (byte*)NativeMemory.Alloc(newSize);
            this.bufferSize = newSize;
            this.BufferGrowths++;
        }

        this.ClearPidTable();
        this.TopGpu.Clear();
        if (status != 0)
        {
            this.Failures++;
            return;
        }

        this.LastInstances = (int)items;
        var item = (PdhFmtCounterValueItemDouble*)this.buffer;
        for (var i = 0; i < items; i++, item++)
        {
            if (item->CStatus != PdhCstatusValidData && item->CStatus != PdhCstatusNewData)
            {
                continue;
            }

            var pid = ParsePid(item->Name);
            if (pid >= 0)
            {
                this.Max(pid, item->DoubleValue / 100.0);
            }
        }

        for (var i = 0; i < this.usedCount; i++)
        {
            var b = this.usedBuckets[i];
            if (this.pidValues[b] > 0)
            {
                var pid = this.pidKeys[b];
                this.TopGpu.Offer(this.pidValues[b], this.processes.FindSlotByPid(pid), pid);
            }
        }

        // TopList tags hold process-sampler slots (or -1 when the PID is not in the snapshot).
        this.processes.CopyNames(this.TopGpu);
    }

    public void AppendValues(StringBuilder sb)
    {
        if (this.InitError is not null)
        {
            sb.Append("INIT ERROR: ").Append(this.InitError).Append("; ");
        }

        sb.Append("instances=").Append(this.LastInstances.ToString(CultureInfo.InvariantCulture))
          .Append(" buffer=").Append((this.bufferSize / 1024).ToString(CultureInfo.InvariantCulture)).Append("KB")
          .Append(" growths=").Append(this.BufferGrowths.ToString(CultureInfo.InvariantCulture))
          .Append(" failures=").Append(this.Failures.ToString(CultureInfo.InvariantCulture))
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
        if (this.query != 0)
        {
            _ = PdhCloseQuery(this.query);
        }

        NativeMemory.Free(this.buffer);
        this.buffer = null;
    }

    /// <summary>Parses the digits after a leading <c>pid_</c>; -1 if the name does not match.</summary>
    private static long ParsePid(char* name)
    {
        if (name == null || name[0] != 'p' || name[1] != 'i' || name[2] != 'd' || name[3] != '_')
        {
            return -1;
        }

        long pid = 0;
        var i = 4;
        var digits = 0;
        while (name[i] >= '0' && name[i] <= '9' && digits < 10)
        {
            pid = (pid * 10) + (name[i] - '0');
            i++;
            digits++;
        }

        return digits == 0 ? -1 : pid;
    }

    private void ClearPidTable()
    {
        for (var i = 0; i < this.usedCount; i++)
        {
            this.pidKeys[this.usedBuckets[i]] = -1;
        }

        this.usedCount = 0;
    }

    private void Max(long pid, double value)
    {
        var mask = PidTableSize - 1;
        var b = (int)((ulong)pid * 0x9E3779B97F4A7C15UL >> 40) & mask;
        while (true)
        {
            var key = this.pidKeys[b];
            if (key == pid)
            {
                if (value > this.pidValues[b])
                {
                    this.pidValues[b] = value;
                }

                return;
            }

            if (key < 0)
            {
                if (this.usedCount >= PidTableSize / 2)
                {
                    return; // table saturated; drop (never expected: < 4096 processes)
                }

                this.pidKeys[b] = pid;
                this.pidValues[b] = value;
                this.usedBuckets[this.usedCount++] = b;
                return;
            }

            b = (b + 1) & mask;
        }
    }
}
