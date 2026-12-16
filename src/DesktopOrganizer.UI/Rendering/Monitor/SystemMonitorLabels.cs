using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>
/// The localized texts the monitor surface draws (ADR-032). Resolved once per culture by
/// <see cref="FromLocalization"/> and handed to the surface, so drawing never touches the localization service.
/// </summary>
/// <param name="TopCpu">Header of the CPU list.</param>
/// <param name="TopGpu">Header of the GPU list.</param>
/// <param name="TopRam">Header of the RAM list.</param>
/// <param name="Up">Upload label of the network graph.</param>
/// <param name="Down">Download label of the network graph.</param>
/// <param name="Free">Suffix of the free disk space.</param>
/// <param name="Lan">Label of the LAN address.</param>
/// <param name="Wan">Label of the WAN address.</param>
/// <param name="Ping">Label of the ping round trip.</param>
/// <param name="Status">Label of the connection status.</param>
/// <param name="Connected">Status text when the ping host replied.</param>
/// <param name="NoReply">Status text when it did not.</param>
/// <param name="NotAvailable">Text shown instead of a value that is not measured.</param>
/// <param name="Units">Byte unit suffixes: B, KB, MB, GB, TB.</param>
/// <param name="Milliseconds">Suffix of the ping round trip.</param>
internal sealed record SystemMonitorLabels(
    string TopCpu,
    string TopGpu,
    string TopRam,
    string Up,
    string Down,
    string Free,
    string Lan,
    string Wan,
    string Ping,
    string Status,
    string Connected,
    string NoReply,
    string NotAvailable,
    IReadOnlyList<string> Units,
    string Milliseconds)
{
    /// <summary>Gets English labels used before localization is available (and by tests).</summary>
    public static SystemMonitorLabels Default { get; } = new(
        "TOP CPU", "TOP GPU", "TOP RAM", "UP", "DN", "FREE", "Lan", "Wan", "Ping", "Status", "Connected", "No reply", "n/a",
        ["B", "KB", "MB", "GB", "TB"],
        "ms");

    /// <summary>Resolves every label in the current culture of <paramref name="localization"/>.</summary>
    /// <param name="localization">The localization service.</param>
    /// <returns>The labels.</returns>
    public static SystemMonitorLabels FromLocalization(ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        var units = new[]
        {
            localization.GetString("SystemMonitor_Unit_B"),
            localization.GetString("SystemMonitor_Unit_KB"),
            localization.GetString("SystemMonitor_Unit_MB"),
            localization.GetString("SystemMonitor_Unit_GB"),
            localization.GetString("SystemMonitor_Unit_TB"),
        };
        return new SystemMonitorLabels(
            localization.GetString("SystemMonitor_Label_TopCpu"),
            localization.GetString("SystemMonitor_Label_TopGpu"),
            localization.GetString("SystemMonitor_Label_TopRam"),
            localization.GetString("SystemMonitor_Label_Up"),
            localization.GetString("SystemMonitor_Label_Down"),
            localization.GetString("SystemMonitor_Label_Free"),
            localization.GetString("SystemMonitor_Label_Lan"),
            localization.GetString("SystemMonitor_Label_Wan"),
            localization.GetString("SystemMonitor_Label_Ping"),
            localization.GetString("SystemMonitor_Label_Status"),
            localization.GetString("SystemMonitor_Label_Connected"),
            localization.GetString("SystemMonitor_Label_NoReply"),
            localization.GetString("SystemMonitor_Label_NotAvailable"),
            units,
            localization.GetString("SystemMonitor_Unit_Ms"));
    }
}
