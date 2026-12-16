using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.Tests.Fakes;

/// <summary>
/// An <see cref="ISystemMetricsService"/> that only counts leases: which sections each live lease asks for and with what
/// ping host. It never produces values (<see cref="TryCopyLatest"/> is always <see langword="false"/>).
/// </summary>
internal sealed class FakeSystemMetricsLeases : ISystemMetricsService
{
    private readonly List<Lease> _leases = [];

    /// <summary>Gets the number of leases acquired so far.</summary>
    public int AcquireCount { get; private set; }

    /// <summary>Gets the number of leases that are currently held.</summary>
    public int ActiveLeases => _leases.Count(l => !l.Disposed);

    /// <summary>Gets the demand of every lease currently held.</summary>
    public IReadOnlyList<SystemMetricsDemand> ActiveDemands => [.. _leases.Where(l => !l.Disposed).Select(l => l.Demand)];

    /// <summary>Gets the ping host of the most recently acquired lease.</summary>
    public string? LastPingHost { get; private set; }

    /// <inheritdoc />
    public IDisposable Acquire(SystemMetricsDemand demand) => Acquire(demand, null);

    /// <inheritdoc />
    public IDisposable Acquire(SystemMetricsDemand demand, string? pingHost)
    {
        AcquireCount++;
        LastPingHost = pingHost;
        var lease = new Lease(demand);
        _leases.Add(lease);
        return lease;
    }

    /// <inheritdoc />
    public bool TryCopyLatest(SystemMetricsSnapshot target, ref long version) => false;

    private sealed class Lease(SystemMetricsDemand demand) : IDisposable
    {
        public SystemMetricsDemand Demand { get; } = demand;

        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }
}
