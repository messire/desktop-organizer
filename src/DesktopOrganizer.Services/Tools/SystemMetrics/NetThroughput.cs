namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// Latest network throughput of <see cref="NetSampler"/>, summed over the selected interfaces.
/// </summary>
/// <param name="DownBytesPerSecond">Received bytes per second.</param>
/// <param name="UpBytesPerSecond">Sent bytes per second.</param>
/// <param name="InterfaceCount">Number of interfaces that contributed.</param>
/// <param name="HasValue"><see langword="false"/> until a delta could be measured (or when no interface is up).</param>
internal readonly record struct NetThroughput(double DownBytesPerSecond, double UpBytesPerSecond, int InterfaceCount, bool HasValue);
