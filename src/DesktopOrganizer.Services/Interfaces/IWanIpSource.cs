using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.Services.Interfaces;

/// <summary>
/// Source of the WAN IP address for <see cref="SystemMetricsService"/> (docs/PLANS/system-monitor-plan.md §1.1):
/// an external request that runs off the sampling thread and must not run unless somebody demanded it. A separate
/// seam so the service can be tested without network access.
/// </summary>
internal interface IWanIpSource : IDisposable
{
    /// <summary>Gets the latest validated address text, or <see langword="null"/> while unknown.</summary>
    string? Latest { get; }

    /// <summary>Gets the approximate position of <see cref="Latest"/> reported with it, or <see langword="null"/> while unknown.</summary>
    GeoPoint? Location { get; }

    /// <summary>Starts the periodic lookup (idempotent). Returns immediately.</summary>
    /// <param name="onChanged">Called, on any thread, when <see cref="Latest"/> changed. Must not throw.</param>
    void Start(Action onChanged);

    /// <summary>Stops the lookup and forgets <see cref="Latest"/> (idempotent).</summary>
    void Stop();
}
