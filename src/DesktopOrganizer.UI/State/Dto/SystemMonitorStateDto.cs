using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopOrganizer.UI.State.Dto;

/// <summary>
/// Schema v7, additive revision 1 (ADR-024 Amendment "Additive revisions", docs/PLANS/system-monitor-plan.md §1.2): the
/// optional <c>pages.items[].systemMonitor</c> object. Its absence on a page means "no system monitor on this page" —
/// <c>StateJson.Options</c>'s <c>WhenWritingNull</c> omits the key then, so a document without a monitor is byte-identical
/// to what revision 0 wrote (apart from <c>schemaRevision</c>). A revision-0 build keeps the whole object in
/// <see cref="PageStateDto.Extras"/> and writes it back untouched.
/// </summary>
internal sealed class SystemMonitorStateDto
{
    /// <summary>
    /// The monitor window's geometry — the same keys and meaning as <see cref="PanelGeometryDto"/>. <see langword="null"/>
    /// when the key is absent (the mapper substitutes defaults).
    /// </summary>
    public PanelGeometryDto? Geometry { get; set; }

    /// <summary>
    /// Names of the enabled blocks, in display order. <see langword="null"/> when the key is absent (the mapper substitutes
    /// the full block list); unknown names are carried through untouched. Plain strings, never an enum.
    /// </summary>
    public List<string?>? Blocks { get; set; }

    /// <summary>The host the ping block targets, or <see langword="null"/> when absent (the mapper substitutes <c>"1.1.1.1"</c>).</summary>
    public string? PingHost { get; set; }

    /// <summary>Whether the WAN-IP lookup is enabled. Absent means <see langword="false"/>.</summary>
    public bool WanIp { get; set; }

    /// <summary>
    /// Revision 2: the monitor's own appearance, or <see langword="null"/> when the key is absent (follow the theme).
    /// </summary>
    public SystemMonitorAppearanceDto? Appearance { get; set; }

    /// <summary>
    /// Revision 3: the geometry of each widget window, by widget key (the same keys and meaning as <see cref="Geometry"/>), or
    /// <see langword="null"/> when the key is absent (every widget sits where it does in the strip). Unknown widget keys are kept.
    /// </summary>
    public Dictionary<string, PanelGeometryDto>? Widgets { get; set; }

    /// <summary>
    /// Unknown JSON keys of this object, captured on load and written back verbatim on save (ADR-024 Amendment
    /// "Additive revisions"). Keys are written exactly as read (no naming policy). <see langword="null"/> when there are none.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extras { get; set; }
}
