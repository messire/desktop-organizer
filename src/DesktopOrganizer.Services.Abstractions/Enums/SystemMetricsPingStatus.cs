namespace DesktopOrganizer.Services.Abstractions;

/// <summary>
/// Outcome of the latest completed ping request in a <see cref="SystemMetricsSnapshot"/>.
/// </summary>
public enum SystemMetricsPingStatus
{
    /// <summary>No request has completed yet, or the host could not be resolved / ICMP is unavailable.</summary>
    Unknown = 0,

    /// <summary>The host replied; <see cref="SystemMetricsSnapshot.PingRoundTripMs"/> is valid.</summary>
    Reply = 1,

    /// <summary>The request timed out or failed.</summary>
    NoReply = 2,
}
