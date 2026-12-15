using System.Windows.Media;
using DesktopOrganizer.UI.Converters;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Theming;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>
/// The frozen brushes and pens the monitor draws with, resolved from the application's unified design system
/// (ADR-047 <c>Theme.*</c> keys) so the strip follows the light/dark/high-contrast theme. A theme switch replaces
/// the resource dictionary, so <see cref="Token"/> (the resolved primary text brush) changes identity and the
/// surface rebuilds the palette.
/// </summary>
internal sealed class SystemMonitorPalette
{
    /// <summary>Opacity of the card fill: the desktop shows faintly through, like the reference skin.</summary>
    public const double CardOpacity = SystemMonitorAppearance.DefaultSurfaceOpacity;

    private static readonly Color FallbackCard = Color.FromRgb(0x20, 0x20, 0x20);
    private static readonly Color FallbackStroke = Color.FromRgb(0x4A, 0x4A, 0x4A);
    private static readonly Color FallbackPrimary = Color.FromRgb(0xFF, 0xFF, 0xFF);
    private static readonly Color FallbackSecondary = Color.FromRgb(0xC5, 0xC5, 0xC5);
    private static readonly Color FallbackAccent = Color.FromRgb(0x4C, 0xC2, 0xFF);
    private static readonly Color FallbackSuccess = Color.FromRgb(0x6C, 0xCB, 0x5F);
    private static readonly Color FallbackCaution = Color.FromRgb(0xFC, 0xE1, 0x00);
    private static readonly Color FallbackCritical = Color.FromRgb(0xFF, 0x99, 0xA4);

    private SystemMonitorPalette(Func<string, object?> lookup, bool highContrast, SystemMonitorAppearance appearance)
    {
        Token = lookup(ThemeKeys.TextPrimary);
        Appearance = appearance;

        // High contrast keeps the system colors: a custom color could make the text unreadable there.
        var primary = !highContrast && TryParse(appearance.TextColor, out var customText)
            ? customText
            : ColorOf(lookup, ThemeKeys.TextPrimary, FallbackPrimary);
        var hasCustomText = !highContrast && TryParse(appearance.TextColor, out _);
        var secondary = ColorOf(lookup, ThemeKeys.TextSecondary, FallbackSecondary);
        var card = ColorOf(lookup, ThemeKeys.SurfaceCard, FallbackCard);
        var stroke = ColorOf(lookup, ThemeKeys.StrokeCard, FallbackStroke);
        var divider = ColorOf(lookup, ThemeKeys.StrokeDivider, FallbackStroke);
        Color customAccent = default;
        var hasCustomAccent = !highContrast && TryParse(appearance.AccentColor, out customAccent);
        var accent = hasCustomAccent ? customAccent : ColorOf(lookup, ThemeKeys.AccentFill, FallbackAccent);

        SuccessColor = ColorOf(lookup, ThemeKeys.TextSuccess, FallbackSuccess);
        CautionColor = ColorOf(lookup, ThemeKeys.TextCaution, FallbackCaution);
        CriticalColor = ColorOf(lookup, ThemeKeys.TextCritical, FallbackCritical);

        // The panel rule (ADR-042): the text color decides whether the card is light or dark, whatever the
        // application theme is. Everything drawn on the card then has to come from that same side.
        if (hasCustomText)
        {
            var side = PanelThemeRules.IsLightSurface(primary) ? ThemePalette.Light : ThemePalette.Dark;
            card = SurfaceComposer.ResolveNeutralBase(accent, primary);
            stroke = side.StrokeCard;
            divider = side.StrokeDivider;
            SuccessColor = side.TextSuccess;
            CautionColor = side.TextCaution;
            CriticalColor = side.TextCritical;
        }

        if (hasCustomAccent)
        {
            card = SurfaceComposer.Mix(card, accent, SurfaceComposer.AmbientAccentRatio);
        }

        FrameAccent = Solid(accent, 1);

        // An accent close to the card (the graphite preset) would hide the map, the graph and the labels.
        if ((hasCustomAccent || hasCustomText)
            && ContrastCalculator.ContrastRatio(accent, card) < ContrastCalculator.MinimumIconContrast)
        {
            accent = primary;
        }

        // Explicit colors (revision 3) win over everything derived above; high contrast keeps the system colors.
        var upload = CautionColor;
        var map = accent;
        var dot = CautionColor;
        if (!highContrast)
        {
            card = Override(appearance.BackgroundColor, card);
            upload = Override(appearance.UploadColor, upload);
            map = Override(appearance.MapColor, map);
            dot = Override(appearance.DotColor, dot);
            SuccessColor = Override(appearance.LoadLowColor, SuccessColor);
            CautionColor = Override(appearance.LoadMediumColor, CautionColor);
            CriticalColor = Override(appearance.LoadHighColor, CriticalColor);
        }

        // High contrast: opaque fills, so nothing shows through the desktop and every edge stays readable.
        Card = Solid(card, highContrast ? 1 : appearance.EffectiveSurfaceOpacity());
        CardPen = FrozenPen(stroke, 1);
        Primary = Solid(primary, 1);
        Secondary = hasCustomText ? Solid(primary, 0.72) : Solid(secondary, 1);
        Accent = Solid(accent, 1);
        Success = Solid(SuccessColor, 1);
        Caution = Solid(CautionColor, 1);
        Critical = Solid(CriticalColor, 1);
        BarTrack = Solid(divider, highContrast ? 1 : 0.55);
        IconPen = hasCustomText ? FrozenPen(primary, 1.2, 0.72) : FrozenPen(secondary, 1.2);
        MapFill = Solid(map, 0.10);
        MapPen = FrozenPen(map, 0.9, 0.75);
        GraphGuidePen = FrozenPen(divider, 1);
        UpFill = Solid(upload, 0.22);
        UpPen = FrozenPen(upload, 1.2);
        DownFill = Solid(accent, 0.22);
        DownPen = FrozenPen(accent, 1.2);
        HeaderRulePen = FrozenPen(divider, 1);
        Dot = Solid(dot, 1);
    }

    /// <summary>Gets the brush of the map's "you are here" dot and its pulse.</summary>
    public Brush Dot { get; }

    /// <summary>Gets the appearance this palette was built with.</summary>
    public SystemMonitorAppearance Appearance { get; }

    /// <summary>Gets the object that identifies the theme this palette was built from.</summary>
    public object? Token { get; }

    /// <summary>Gets the card fill.</summary>
    public Brush Card { get; }

    /// <summary>Gets the card border.</summary>
    public Pen CardPen { get; }

    /// <summary>Gets the primary text brush.</summary>
    public Brush Primary { get; }

    /// <summary>Gets the secondary (labels, captions) text brush.</summary>
    public Brush Secondary { get; }

    /// <summary>Gets the accent brush (labels of the address block, download graph).</summary>
    public Brush Accent { get; }

    /// <summary>Gets the accent of the widget frame: the chosen one as is, like a panel's, even where <see cref="Accent"/> had to change for contrast.</summary>
    public Brush FrameAccent { get; }

    /// <summary>Gets the success brush (low load text).</summary>
    public Brush Success { get; }

    /// <summary>Gets the pen of the header line-art icons.</summary>
    public Pen IconPen { get; }

    /// <summary>Gets the caution brush (upload graph, medium load text).</summary>
    public Brush Caution { get; }

    /// <summary>Gets the critical brush (high load text).</summary>
    public Brush Critical { get; }

    /// <summary>Gets the empty part of a usage bar.</summary>
    public Brush BarTrack { get; }

    /// <summary>Gets the low end of the usage gradient.</summary>
    public Color SuccessColor { get; }

    /// <summary>Gets the middle of the usage gradient.</summary>
    public Color CautionColor { get; }

    /// <summary>Gets the high end of the usage gradient.</summary>
    public Color CriticalColor { get; }

    /// <summary>Gets the fill of the continents.</summary>
    public Brush MapFill { get; }

    /// <summary>Gets the outline of the continents.</summary>
    public Pen MapPen { get; }

    /// <summary>Gets the pen of the graph's centre line.</summary>
    public Pen GraphGuidePen { get; }

    /// <summary>Gets the upload area fill.</summary>
    public Brush UpFill { get; }

    /// <summary>Gets the upload line.</summary>
    public Pen UpPen { get; }

    /// <summary>Gets the download area fill.</summary>
    public Brush DownFill { get; }

    /// <summary>Gets the download line.</summary>
    public Pen DownPen { get; }

    /// <summary>Gets the rule under a list header.</summary>
    public Pen HeaderRulePen { get; }

    /// <summary>Builds the palette from <paramref name="lookup"/> (a resource lookup; unresolved keys use neutral fallbacks).</summary>
    /// <param name="lookup">Resource key to resource, or <see langword="null"/> when missing.</param>
    /// <param name="highContrast">Whether to use opaque fills; <see langword="null"/> reads <see cref="SystemParameters.HighContrast"/>.</param>
    /// <param name="appearance">The monitor's own colors and opacity; <see langword="null"/> follows the theme.</param>
    /// <returns>The palette.</returns>
    public static SystemMonitorPalette Create(Func<string, object?> lookup, bool? highContrast = null, SystemMonitorAppearance? appearance = null)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        return new SystemMonitorPalette(lookup, highContrast ?? SystemParameters.HighContrast, appearance ?? SystemMonitorAppearance.Theme);
    }

    /// <summary>The text brush for a 0..1 load like the reference skin: below 50 % success (green), below 80 % caution (yellow), else critical (red).</summary>
    /// <param name="load">The load.</param>
    /// <returns>A frozen brush.</returns>
    public Brush LoadBrush(double load) => load < 0.5 ? Success : load < 0.8 ? Caution : Critical;

    private static Color Override(string? hex, Color fallback) => TryParse(hex, out var color) ? color : fallback;

    private static bool TryParse(string? hex, out Color color)
    {
        color = default;
        return !string.IsNullOrWhiteSpace(hex) && HexBrushConverter.TryParseColor(hex, out color);
    }

    private static Color ColorOf(Func<string, object?> lookup, string key, Color fallback)
        => lookup(key) is SolidColorBrush brush ? brush.Color : fallback;

    private static Brush Solid(Color color, double opacity)
    {
        var brush = new SolidColorBrush(color) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Color color, double thickness, double opacity = 1)
    {
        var pen = new Pen(Solid(color, opacity), thickness) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }
}
