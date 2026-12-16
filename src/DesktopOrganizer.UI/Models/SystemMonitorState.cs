using System.Text.Json;

namespace DesktopOrganizer.UI.Models;

/// <summary>
/// Persisted state of the optional system-monitor panel of one page (<c>pages.items[].systemMonitor</c>, schema v7
/// revision 1, docs/PLANS/system-monitor-plan.md §1.2). Immutable; carried by <see cref="PageDescriptor.SystemMonitor"/>
/// (<see langword="null"/> = the page has no monitor). Lives in the same layer as <see cref="PageDescriptor"/>.
/// </summary>
/// <remarks>
/// <see cref="Blocks"/> is deliberately a list of plain strings: names this build does not know are preserved on
/// save and skipped at render time. <see cref="Extras"/> carries unknown sub-keys of the <c>systemMonitor</c> object.
/// </remarks>
public sealed record SystemMonitorState
{
    /// <summary>The default ping target when the persisted value is missing or blank.</summary>
    public const string DefaultPingHost = "1.1.1.1";

    /// <summary>The block names written/assumed when the persisted list is missing, in display order.</summary>
    public static IReadOnlyList<string> DefaultBlocks { get; } =
        ["clock", "disks", "cpu", "net", "topCpu", "topGpu", "topRam", "ip", "ping", "map"];

    /// <summary>The monitor window's geometry.</summary>
    public SystemMonitorGeometry Geometry { get; init; } = new();

    /// <summary>Enabled block names in display order (unknown names included).</summary>
    public IReadOnlyList<string> Blocks { get; init; } = DefaultBlocks;

    /// <summary>The host the ping block targets.</summary>
    public string PingHost { get; init; } = DefaultPingHost;

    /// <summary>Whether the WAN-IP lookup is enabled (off by default — privacy).</summary>
    public bool WanIp { get; init; }

    /// <summary>The monitor's own appearance (schema revision 2); <see cref="SystemMonitorAppearance.Theme"/> follows the application theme.</summary>
    public SystemMonitorAppearance Appearance { get; init; } = SystemMonitorAppearance.Theme;

    /// <summary>
    /// Geometry of each widget window (schema revision 3), by widget key; a widget without an entry is placed where it sits in
    /// the strip at <see cref="Geometry"/>. Keys this build does not know are carried through.
    /// </summary>
    public IReadOnlyDictionary<string, SystemMonitorGeometry> Widgets { get; init; } = new Dictionary<string, SystemMonitorGeometry>();

    /// <summary>Unknown sub-keys of the <c>systemMonitor</c> object, written back verbatim; <see langword="null"/> when none.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Extras { get; init; }
}

/// <summary>
/// The monitor's own colors and card opacity (<c>systemMonitor.appearance</c>, schema v7 revision 2). A <see langword="null"/>
/// value follows the application theme. Colors stay opaque strings (hex as written) so that a value this build cannot
/// parse survives a load/save cycle; the renderer falls back to the theme for it.
/// </summary>
public sealed record SystemMonitorAppearance
{
    /// <summary>The default card opacity (the desktop shows faintly through, like the reference skin).</summary>
    public const double DefaultSurfaceOpacity = 0.86;

    /// <summary>The lowest card opacity the renderer uses.</summary>
    public const double MinSurfaceOpacity = 0.2;

    /// <summary>Gets the appearance that follows the theme everywhere.</summary>
    public static SystemMonitorAppearance Theme { get; } = new();

    /// <summary>Hex accent color, or <see langword="null"/> for the theme's.</summary>
    public string? AccentColor { get; init; }

    /// <summary>Hex text color, or <see langword="null"/> for the theme's.</summary>
    public string? TextColor { get; init; }

    /// <summary>Hex color of the card background, or <see langword="null"/> for the theme's (revision 3).</summary>
    public string? BackgroundColor { get; init; }

    /// <summary>Hex color of the upload graph, or <see langword="null"/> for the theme's (revision 3).</summary>
    public string? UploadColor { get; init; }

    /// <summary>Hex color of the map's land and outline, or <see langword="null"/> for the theme's (revision 3).</summary>
    public string? MapColor { get; init; }

    /// <summary>Hex color of the map's location dot and its pulse, or <see langword="null"/> for the theme's (revision 3).</summary>
    public string? DotColor { get; init; }

    /// <summary>Hex color of the load scale below 50 %, or <see langword="null"/> for the theme's (revision 3).</summary>
    public string? LoadLowColor { get; init; }

    /// <summary>Hex color of the load scale from 50 to 80 %, or <see langword="null"/> for the theme's (revision 3).</summary>
    public string? LoadMediumColor { get; init; }

    /// <summary>Hex color of the load scale from 80 %, or <see langword="null"/> for the theme's (revision 3).</summary>
    public string? LoadHighColor { get; init; }

    /// <summary>Card opacity as stored, or <see langword="null"/> for <see cref="DefaultSurfaceOpacity"/>.</summary>
    public double? SurfaceOpacity { get; init; }

    /// <summary>Unknown sub-keys of the <c>appearance</c> object, written back verbatim; <see langword="null"/> when none.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Extras { get; init; }

    /// <summary>Gets a value indicating whether nothing is customized and no unknown key needs carrying (the object is then omitted).</summary>
    public bool IsTheme => AccentColor is null && TextColor is null && SurfaceOpacity is null && BackgroundColor is null && UploadColor is null && MapColor is null && DotColor is null && LoadLowColor is null && LoadMediumColor is null && LoadHighColor is null
        && Extras is not { Count: > 0 };

    /// <summary>The opacity to render the cards with.</summary>
    /// <returns><see cref="SurfaceOpacity"/> clamped to <c>[<see cref="MinSurfaceOpacity"/>, 1]</c>, or the default.</returns>
    public double EffectiveSurfaceOpacity()
        => SurfaceOpacity is { } value && double.IsFinite(value) ? Math.Clamp(value, MinSurfaceOpacity, 1) : DefaultSurfaceOpacity;
}

/// <summary>
/// Geometry of the system-monitor window: the same keys and meaning as the persisted <c>PanelGeometryDto</c>.
/// <see cref="WindowState"/>, <see cref="GeometryMode"/> and <see cref="SizingMode"/> stay opaque strings so that an
/// unrecognised value survives a load/save cycle untouched; interpret them with the existing tolerant parsers.
/// </summary>
public sealed record SystemMonitorGeometry
{
    /// <summary>Left position, in DIP.</summary>
    public int X { get; init; }

    /// <summary>Top position, in DIP.</summary>
    public int Y { get; init; }

    /// <summary>Width, in DIP.</summary>
    public int Width { get; init; }

    /// <summary>Height, in DIP.</summary>
    public int Height { get; init; }

    /// <summary>Device id of the monitor last used, or <see langword="null"/> if unknown.</summary>
    public string? MonitorDeviceId { get; init; }

    /// <summary>Member name of the window state (opaque).</summary>
    public string WindowState { get; init; } = "Normal";

    /// <summary>Whether the window is rolled up.</summary>
    public bool IsRolledUp { get; init; }

    /// <summary>Whether the window is shown.</summary>
    public bool IsVisible { get; init; } = true;

    /// <summary>Member name of the geometry mode (opaque).</summary>
    public string GeometryMode { get; init; } = "LegacyFreeform";

    /// <summary>Width span in grid units, or <see langword="null"/>.</summary>
    public int? WidthSpanUnits { get; init; }

    /// <summary>Height span in grid units, or <see langword="null"/>.</summary>
    public int? HeightSpanUnits { get; init; }

    /// <summary>Member name of the sizing mode (opaque).</summary>
    public string SizingMode { get; init; } = "Manual";

    /// <summary>Unknown sub-keys of the <c>geometry</c> object, written back verbatim; <see langword="null"/> when none.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Extras { get; init; }
}
