using System.Text;

namespace SysmonProbe.Samplers;

/// <summary>
/// One metric source. <see cref="Sample"/> is called on the probe's single sampling thread at
/// <see cref="PeriodSeconds"/> cadence and must not allocate in steady state (stackalloc / buffers owned by
/// the sampler). Strings are produced only by <see cref="AppendValues"/>, which runs at report time.
/// </summary>
internal interface ISampler : IDisposable
{
    /// <summary>Gets the short name printed in the SAMPLER column.</summary>
    string Name { get; }

    /// <summary>Gets the production cadence in seconds (docs/PLANS/system-monitor-plan.md §0.2).</summary>
    int PeriodSeconds { get; }

    /// <summary>Gets a value indicating whether allocations of this sampler are excluded from the 0 B/tick gate (WAN only).</summary>
    bool ExcludedFromAllocationGate { get; }

    /// <summary>Gets the timing/allocation counters filled by the sampling loop.</summary>
    SamplerStats Stats { get; }

    /// <summary>Takes one sample.</summary>
    /// <param name="nowTicks">Current <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> value.</param>
    void Sample(long nowTicks);

    /// <summary>Appends a human-readable view of the latest values (report time only; may allocate).</summary>
    /// <param name="sb">Target builder.</param>
    void AppendValues(StringBuilder sb);
}
