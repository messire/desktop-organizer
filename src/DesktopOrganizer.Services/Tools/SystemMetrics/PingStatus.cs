namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// Outcome of the latest completed echo request of <see cref="PingSampler"/>.
/// </summary>
internal enum PingStatus
{
    /// <summary>No request has completed yet, or the host could not be resolved / ICMP is unavailable.</summary>
    Unknown = 0,

    /// <summary>The host replied; the round-trip time is valid.</summary>
    Reply = 1,

    /// <summary>The request timed out or failed (unreachable, error status).</summary>
    NoReply = 2,
}
