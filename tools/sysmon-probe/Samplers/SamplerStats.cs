using System.Diagnostics;

namespace SysmonProbe.Samplers;

/// <summary>
/// Per-sampler call statistics for the steady-state window. The duration array is preallocated for the
/// expected number of calls so recording never allocates; percentiles are computed at report time.
/// </summary>
internal sealed class SamplerStats
{
    private readonly long[] durations;

    public SamplerStats(int capacity) => this.durations = new long[Math.Max(capacity, 16)];

    public int Calls { get; private set; }

    public long TotalTicks { get; private set; }

    public long MaxTicks { get; private set; }

    public long AllocatedBytes { get; private set; }

    /// <summary>Gets the number of calls that did not fit into the preallocated array (only affects p95).</summary>
    public int Dropped { get; private set; }

    public void Record(long elapsedTicks, long allocatedBytes)
    {
        if (this.Calls - this.Dropped < this.durations.Length)
        {
            this.durations[this.Calls - this.Dropped] = elapsedTicks;
        }
        else
        {
            this.Dropped++;
        }

        this.Calls++;
        this.TotalTicks += elapsedTicks;
        this.AllocatedBytes += allocatedBytes;
        if (elapsedTicks > this.MaxTicks)
        {
            this.MaxTicks = elapsedTicks;
        }
    }

    public double AverageMs => this.Calls == 0 ? 0 : TicksToMs(this.TotalTicks) / this.Calls;

    public double MaxMs => TicksToMs(this.MaxTicks);

    public double TotalMs => TicksToMs(this.TotalTicks);

    public double AllocatedBytesPerCall => this.Calls == 0 ? 0 : (double)this.AllocatedBytes / this.Calls;

    /// <summary>Report time only: sorts a copy of the recorded durations.</summary>
    public double P95Ms()
    {
        var stored = this.Calls - this.Dropped;
        if (stored == 0)
        {
            return 0;
        }

        var copy = new long[stored];
        Array.Copy(this.durations, copy, stored);
        Array.Sort(copy);
        var index = (int)Math.Ceiling(0.95 * stored) - 1;
        return TicksToMs(copy[Math.Clamp(index, 0, stored - 1)]);
    }

    public static double TicksToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
}
