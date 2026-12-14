using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using static SysmonProbe.NativeMethods;

namespace SysmonProbe.Samplers;

/// <summary>
/// Per-core CPU load from NtQuerySystemInformation(SystemProcessorPerformanceInformation). Busy share of a core
/// = 1 − Δidle / Δ(kernel + user) (kernel time includes idle). All arrays are sized once at construction.
/// Limitation: class 8 reports the processors of the calling thread's processor group (≤ 64 logical CPUs).
/// </summary>
internal sealed unsafe class CpuCoreSampler : ISampler
{
    private const int MaxCores = 64;

    private readonly SystemProcessorPerformanceInformation* buffer;
    private readonly uint bufferBytes;
    private readonly long[] lastIdle;
    private readonly long[] lastTotal;
    private readonly double[] usage;
    private bool primed;
    private bool disposed;

    public CpuCoreSampler(int steadyCalls)
    {
        this.Stats = new SamplerStats(steadyCalls);
        this.bufferBytes = (uint)(MaxCores * sizeof(SystemProcessorPerformanceInformation));
        this.buffer = (SystemProcessorPerformanceInformation*)NativeMemory.AllocZeroed(this.bufferBytes);
        uint returned = 0;
        var status = NtQuerySystemInformation(SystemProcessorPerformanceInformationClass, this.buffer, this.bufferBytes, &returned);
        if (status != StatusSuccess)
        {
            NativeMemory.Free(this.buffer);
            this.buffer = null;
            throw new InvalidOperationException("NtQuerySystemInformation(SystemProcessorPerformanceInformation) failed: 0x" + status.ToString("X8", CultureInfo.InvariantCulture));
        }

        this.Cores = (int)(returned / (uint)sizeof(SystemProcessorPerformanceInformation));
        this.lastIdle = new long[this.Cores];
        this.lastTotal = new long[this.Cores];
        this.usage = new double[this.Cores];
    }

    public string Name => "cpu";

    public int PeriodSeconds => 1;

    public bool ExcludedFromAllocationGate => false;

    public SamplerStats Stats { get; }

    public int Cores { get; }

    public double Total { get; private set; }

    public void Sample(long nowTicks)
    {
        uint returned = 0;
        if (NtQuerySystemInformation(SystemProcessorPerformanceInformationClass, this.buffer, this.bufferBytes, &returned) != StatusSuccess)
        {
            return;
        }

        var n = Math.Min(this.Cores, (int)(returned / (uint)sizeof(SystemProcessorPerformanceInformation)));
        long sumBusy = 0;
        long sumTotal = 0;
        for (var i = 0; i < n; i++)
        {
            var p = this.buffer + i;
            var total = p->KernelTime + p->UserTime;
            var idle = p->IdleTime;
            if (this.primed)
            {
                var dTotal = total - this.lastTotal[i];
                var dIdle = idle - this.lastIdle[i];
                this.usage[i] = dTotal > 0 ? Math.Clamp(1.0 - ((double)dIdle / dTotal), 0, 1) : 0;
                sumBusy += dTotal - dIdle;
                sumTotal += dTotal;
            }

            this.lastTotal[i] = total;
            this.lastIdle[i] = idle;
        }

        if (this.primed && sumTotal > 0)
        {
            this.Total = Math.Clamp((double)sumBusy / sumTotal, 0, 1);
        }

        this.primed = true;
    }

    public void AppendValues(StringBuilder sb)
    {
        sb.Append("total=").Append((this.Total * 100).ToString("0.0", CultureInfo.InvariantCulture)).Append("% cores=[");
        for (var i = 0; i < this.Cores; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append((this.usage[i] * 100).ToString("0", CultureInfo.InvariantCulture));
        }

        sb.Append(']');
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        NativeMemory.Free(this.buffer);
    }
}
