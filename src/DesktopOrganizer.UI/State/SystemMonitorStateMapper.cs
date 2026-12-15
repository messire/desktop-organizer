using System.Text.Json;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.State.Dto;

namespace DesktopOrganizer.UI.State;

/// <summary>
/// Maps the optional <c>pages.items[].systemMonitor</c> DTO (schema v7 revisions 1–2) to <see cref="SystemMonitorState"/> and
/// back. Never throws on corrupted input: missing keys take their defaults, a blank ping host falls back to
/// <see cref="SystemMonitorState.DefaultPingHost"/>, unknown block names and sub-keys are carried through.
/// </summary>
internal static class SystemMonitorStateMapper
{
    /// <summary>Maps a deserialized DTO to the model; <see langword="null"/> (no monitor on the page) stays <see langword="null"/>.</summary>
    /// <param name="dto">The just-deserialized <c>systemMonitor</c> object, or <see langword="null"/> when the key was absent.</param>
    public static SystemMonitorState? FromDto(SystemMonitorStateDto? dto)
    {
        if (dto is null)
        {
            return null;
        }

        return new SystemMonitorState
        {
            Geometry = GeometryFromDto(dto.Geometry ?? new PanelGeometryDto()),
            Blocks = dto.Blocks is null
                ? SystemMonitorState.DefaultBlocks
                : [.. dto.Blocks.Where(b => !string.IsNullOrWhiteSpace(b)).Select(b => b!)],
            PingHost = string.IsNullOrWhiteSpace(dto.PingHost) ? SystemMonitorState.DefaultPingHost : dto.PingHost,
            WanIp = dto.WanIp,
            Appearance = dto.Appearance is { } a
                ? new SystemMonitorAppearance
                {
                    AccentColor = Blank(a.AccentColor),
                    TextColor = Blank(a.TextColor),
                    SurfaceOpacity = a.SurfaceOpacity,
                    BackgroundColor = Blank(a.BackgroundColor),
                    UploadColor = Blank(a.UploadColor),
                    MapColor = Blank(a.MapColor),
                    DotColor = Blank(a.DotColor),
                    LoadLowColor = Blank(a.LoadLowColor),
                    LoadMediumColor = Blank(a.LoadMediumColor),
                    LoadHighColor = Blank(a.LoadHighColor),
                    Extras = CopyOrNull(a.Extras),
                }
                : SystemMonitorAppearance.Theme,
            Widgets = dto.Widgets is null
                ? new Dictionary<string, SystemMonitorGeometry>()
                : dto.Widgets.Where(w => !string.IsNullOrWhiteSpace(w.Key) && w.Value is not null)
                    .ToDictionary(w => w.Key, w => GeometryFromDto(w.Value), StringComparer.Ordinal),
            Extras = CopyOrNull(dto.Extras),
        };
    }

    /// <summary>Maps the model to a DTO; <see langword="null"/> (no monitor) stays <see langword="null"/> so the key is omitted.</summary>
    /// <param name="state">The page's monitor state, or <see langword="null"/>.</param>
    public static SystemMonitorStateDto? ToDto(SystemMonitorState? state)
    {
        if (state is null)
        {
            return null;
        }

        return new SystemMonitorStateDto
        {
            Geometry = GeometryToDto(state.Geometry),
            Blocks = [.. state.Blocks],
            PingHost = state.PingHost,
            WanIp = state.WanIp,
            Appearance = state.Appearance is { IsTheme: false } a
                ? new SystemMonitorAppearanceDto
                {
                    AccentColor = a.AccentColor,
                    TextColor = a.TextColor,
                    SurfaceOpacity = a.SurfaceOpacity,
                    BackgroundColor = a.BackgroundColor,
                    UploadColor = a.UploadColor,
                    MapColor = a.MapColor,
                    DotColor = a.DotColor,
                    LoadLowColor = a.LoadLowColor,
                    LoadMediumColor = a.LoadMediumColor,
                    LoadHighColor = a.LoadHighColor,
                    Extras = CopyOrNull(a.Extras),
                }
                : null,
            Widgets = state.Widgets.Count == 0 ? null : state.Widgets.ToDictionary(w => w.Key, w => GeometryToDto(w.Value), StringComparer.Ordinal),
            Extras = CopyOrNull(state.Extras),
        };
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static SystemMonitorGeometry GeometryFromDto(PanelGeometryDto geometry) => new()
    {
        X = geometry.X,
        Y = geometry.Y,
        Width = geometry.Width,
        Height = geometry.Height,
        MonitorDeviceId = geometry.MonitorDeviceId,
        WindowState = geometry.WindowState ?? nameof(System.Windows.WindowState.Normal),
        IsRolledUp = geometry.IsRolledUp,
        IsVisible = geometry.IsVisible,
        GeometryMode = geometry.GeometryMode ?? "LegacyFreeform",
        WidthSpanUnits = geometry.WidthSpanUnits,
        HeightSpanUnits = geometry.HeightSpanUnits,
        SizingMode = geometry.SizingMode ?? "Manual",
        Extras = CopyOrNull(geometry.Extras),
    };

    private static PanelGeometryDto GeometryToDto(SystemMonitorGeometry g) => new()
    {
        X = g.X,
        Y = g.Y,
        Width = g.Width,
        Height = g.Height,
        MonitorDeviceId = g.MonitorDeviceId,
        WindowState = g.WindowState,
        IsRolledUp = g.IsRolledUp,
        IsVisible = g.IsVisible,
        GeometryMode = g.GeometryMode,
        WidthSpanUnits = g.WidthSpanUnits,
        HeightSpanUnits = g.HeightSpanUnits,
        SizingMode = g.SizingMode,
        Extras = CopyOrNull(g.Extras),
    };

    private static Dictionary<string, JsonElement>? CopyOrNull(IReadOnlyDictionary<string, JsonElement>? source)
        => source is { Count: > 0 } ? new Dictionary<string, JsonElement>(source) : null;
}
