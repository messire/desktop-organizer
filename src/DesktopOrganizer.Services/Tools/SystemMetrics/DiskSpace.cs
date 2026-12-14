namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// Free/total space of one fixed drive as last measured by <see cref="DiskSampler"/>.
/// </summary>
/// <param name="Letter">Drive letter, <c>'A'</c>..<c>'Z'</c>.</param>
/// <param name="IsAvailable"><see langword="false"/> when the last query failed (render as "n/a").</param>
/// <param name="FreeBytes">Free bytes available to the user.</param>
/// <param name="TotalBytes">Total bytes visible to the user.</param>
internal readonly record struct DiskSpace(char Letter, bool IsAvailable, ulong FreeBytes, ulong TotalBytes);
