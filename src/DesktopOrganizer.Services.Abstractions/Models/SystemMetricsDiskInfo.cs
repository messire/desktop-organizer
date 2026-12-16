namespace DesktopOrganizer.Services.Abstractions;

/// <summary>
/// Free/total space of one fixed drive in a <see cref="SystemMetricsSnapshot"/>.
/// </summary>
/// <param name="Letter">Drive letter, <c>'A'</c>..<c>'Z'</c>.</param>
/// <param name="IsAvailable"><see langword="false"/> when the last query failed (render as "n/a").</param>
/// <param name="FreeBytes">Free bytes available to the user.</param>
/// <param name="TotalBytes">Total bytes visible to the user.</param>
public readonly record struct SystemMetricsDiskInfo(char Letter, bool IsAvailable, ulong FreeBytes, ulong TotalBytes);
