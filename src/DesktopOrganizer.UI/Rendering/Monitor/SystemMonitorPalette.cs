using System.Windows.Media;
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
    public const double CardOpacity = 0.86;

    private static readonly Color FallbackCard = Color.FromRgb(0x20, 0x20, 0x20);
    private static readonly Color FallbackStroke = Color.FromRgb(0x4A, 0x4A, 0x4A);
    private static readonly Color FallbackPrimary = Color.FromRgb(0xFF, 0xFF, 0xFF);
    private static readonly Color FallbackSecondary = Color.FromRgb(0xC5, 0xC5, 0xC5);
    private static readonly Color FallbackAccent = Color.FromRgb(0x4C, 0xC2, 0xFF);
    private static readonly Color FallbackSuccess = Color.FromRgb(0x6C, 0xCB, 0x5F);
    private static readonly Color FallbackCaution = Color.FromRgb(0xFC, 0xE1, 0x00);
    private static readonly Color FallbackCritical = Color.FromRgb(0xFF, 0x99, 0xA4);

    private SystemMonitorPalette(Func<string, object?> lookup)
    {
        Token = lookup(ThemeKeys.TextPrimary);
        var primary = ColorOf(lookup, ThemeKeys.TextPrimary, FallbackPrimary);
        var secondary = ColorOf(lookup, ThemeKeys.TextSecondary, FallbackSecondary);
        var card = ColorOf(lookup, ThemeKeys.SurfaceCard, FallbackCard);
        var stroke = ColorOf(lookup, ThemeKeys.StrokeCard, FallbackStroke);
        var divider = ColorOf(lookup, ThemeKeys.StrokeDivider, FallbackStroke);
        var accent = ColorOf(lookup, ThemeKeys.AccentFill, FallbackAccent);

        SuccessColor = ColorOf(lookup, ThemeKeys.TextSuccess, FallbackSuccess);
        CautionColor = ColorOf(lookup, ThemeKeys.TextCaution, FallbackCaution);
        CriticalColor = ColorOf(lookup, ThemeKeys.TextCritical, FallbackCritical);

        Card = Solid(card, CardOpacity);
        CardPen = FrozenPen(stroke, 1);
        Primary = Solid(primary, 1);
        Secondary = Solid(secondary, 1);
        Accent = Solid(accent, 1);
        Caution = Solid(CautionColor, 1);
        Critical = Solid(CriticalColor, 1);
        BarTrack = Solid(divider, 0.55);
        MapFill = Solid(accent, 0.10);
        MapPen = FrozenPen(accent, 0.9, 0.75);
        GraphGuidePen = FrozenPen(divider, 1);
        UpFill = Solid(CautionColor, 0.22);
        UpPen = FrozenPen(CautionColor, 1.2);
        DownFill = Solid(accent, 0.22);
        DownPen = FrozenPen(accent, 1.2);
        HeaderRulePen = FrozenPen(divider, 1);
    }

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
    /// <returns>The palette.</returns>
    public static SystemMonitorPalette Create(Func<string, object?> lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        return new SystemMonitorPalette(lookup);
    }

    /// <summary>The text brush for a 0..1 load: success, caution or critical.</summary>
    /// <param name="load">The load.</param>
    /// <returns>A frozen brush.</returns>
    public Brush LoadBrush(double load) => load >= 0.85 ? Critical : load >= 0.6 ? Caution : Primary;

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
