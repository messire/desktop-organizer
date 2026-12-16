using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopOrganizer.UI.State.Dto;

/// <summary>
/// Schema v7, additive revision 2 (ADR-024 Amendment "Additive revisions", ADR-051): the optional
/// <c>pages.items[].systemMonitor.appearance</c> object — the monitor's own colors and card opacity, the same keys and
/// meaning as the panel <see cref="PanelAppearanceDto"/> fields of the same name. Every key is optional: absent means
/// "follow the application theme". <c>StateJson.Options</c>' <c>WhenWritingNull</c> omits an unset key, and the whole
/// object is omitted while nothing is customized, so a monitor without custom appearance is written exactly as
/// revision 1 wrote it (apart from <c>schemaRevision</c>). A revision-1 build keeps the object in
/// <see cref="SystemMonitorStateDto.Extras"/> and writes it back untouched.
/// </summary>
internal sealed class SystemMonitorAppearanceDto
{
    /// <summary>Hex string of the accent color (labels, graphs, map), or <see langword="null"/> for the theme's.</summary>
    public string? AccentColor { get; set; }

    /// <summary>Hex string of the text color, or <see langword="null"/> for the theme's.</summary>
    public string? TextColor { get; set; }

    /// <summary>Revision 3: hex color of the card background, or <see langword="null"/> for the theme's.</summary>
    public string? BackgroundColor { get; set; }

    /// <summary>Revision 3: hex color of the upload graph, or <see langword="null"/> for the theme's.</summary>
    public string? UploadColor { get; set; }

    /// <summary>Revision 3: hex color of the map's land and outline, or <see langword="null"/> for the theme's.</summary>
    public string? MapColor { get; set; }

    /// <summary>Revision 3: hex color of the map's location dot and its pulse, or <see langword="null"/> for the theme's.</summary>
    public string? DotColor { get; set; }

    /// <summary>Revision 3: hex color of the load scale below 50 %, or <see langword="null"/> for the theme's.</summary>
    public string? LoadLowColor { get; set; }

    /// <summary>Revision 3: hex color of the load scale from 50 to 80 %, or <see langword="null"/> for the theme's.</summary>
    public string? LoadMediumColor { get; set; }

    /// <summary>Revision 3: hex color of the load scale from 80 %, or <see langword="null"/> for the theme's.</summary>
    public string? LoadHighColor { get; set; }

    /// <summary>Opacity of the cards, stored as-is (clamped to <c>[0.2, 1]</c> when rendered), or <see langword="null"/> for the default.</summary>
    public double? SurfaceOpacity { get; set; }

    /// <summary>Unknown JSON keys of this object, written back verbatim; <see langword="null"/> when there are none.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extras { get; set; }
}
