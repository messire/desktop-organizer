namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// One metric source of the system monitor (docs/PLANS/system-monitor-plan.md §1.1). <see cref="Sample"/> is
/// called on the metrics service's single sampling thread and must not allocate in steady state: all buffers
/// are owned by the sampler and created once. Latest values are read by the same thread (or under the
/// sampler's own synchronisation, see <see cref="PingSampler"/>) and copied into the service's snapshot.
/// Failures never throw: they leave the sampler in an explicit "no value" state.
/// </summary>
internal interface ISystemMetricsSampler : IDisposable
{
    /// <summary>Gets the production cadence (§0.2 of the plan).</summary>
    TimeSpan Period { get; }

    /// <summary>Takes one sample.</summary>
    /// <param name="timestamp">Current <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> value.</param>
    void Sample(long timestamp);
}
