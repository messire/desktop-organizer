namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// Latest ping result of <see cref="PingSampler"/>.
/// </summary>
/// <param name="Status">Outcome of the latest completed request.</param>
/// <param name="RoundTripMs">Round-trip time in milliseconds when <paramref name="Status"/> is <see cref="PingStatus.Reply"/>; otherwise -1.</param>
internal readonly record struct PingReading(PingStatus Status, int RoundTripMs);
