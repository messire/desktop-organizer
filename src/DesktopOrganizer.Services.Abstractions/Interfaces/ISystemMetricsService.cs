namespace DesktopOrganizer.Services.Abstractions;

/// <summary>
/// Shared source of system-monitor metrics (docs/PLANS/system-monitor-plan.md §1.1). One background thread
/// samples only the sections that live leases ask for and publishes the latest values; with no lease nothing
/// runs and the thread waits on an event (no timer wake-ups). Consumers never receive callbacks: they poll
/// <see cref="TryCopyLatest"/> from their own thread (the UI timer), so nothing is posted to a dispatcher.
/// </summary>
public interface ISystemMetricsService
{
    /// <summary>Ping host used when a lease does not name one.</summary>
    const string DefaultPingHost = "1.1.1.1";

    /// <summary>
    /// Starts sampling the requested sections until the returned lease is disposed. Leases are reference
    /// counted per section; disposing the last lease of a section stops its sampler. Never blocks.
    /// </summary>
    /// <param name="demand">Sections needed.</param>
    /// <returns>The lease; dispose it (any thread, idempotent) when the sections are no longer visible.</returns>
    IDisposable Acquire(SystemMetricsDemand demand);

    /// <summary>
    /// <see cref="Acquire(SystemMetricsDemand)"/> with an explicit ping host (IPv4 literal or host name).
    /// With several live leases that name a host, the most recently acquired one wins; when it is released the
    /// previous one applies again. <see langword="null"/>/blank means <see cref="DefaultPingHost"/>.
    /// </summary>
    /// <param name="demand">Sections needed.</param>
    /// <param name="pingHost">Host to ping while <see cref="SystemMetricsDemand.Ping"/> is demanded.</param>
    /// <returns>The lease.</returns>
    IDisposable Acquire(SystemMetricsDemand demand, string? pingHost);

    /// <summary>
    /// Copies the latest published values into <paramref name="target"/> if they are newer than
    /// <paramref name="version"/>. Allocation-free in steady state; thread-safe.
    /// </summary>
    /// <param name="target">Reusable snapshot owned by the caller.</param>
    /// <param name="version">Version last seen by the caller (0 initially); updated on a copy.</param>
    /// <returns><see langword="true"/> if <paramref name="target"/> was updated; <see langword="false"/> if nothing changed.</returns>
    bool TryCopyLatest(SystemMetricsSnapshot target, ref long version);
}
