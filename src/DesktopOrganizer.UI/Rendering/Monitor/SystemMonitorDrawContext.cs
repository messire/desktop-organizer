using System.Globalization;
using System.Windows.Media;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>
/// Everything a block needs to draw and nothing that changes per frame: palette, labels, typefaces, the DPI the
/// text is measured for, and caches of the expensive immutable objects (static <see cref="FormattedText"/> labels,
/// usage gradients per bar width). Owned by the surface; replaced wholesale when the theme, culture or DPI changes.
/// </summary>
internal sealed class SystemMonitorDrawContext
{
    private readonly Dictionary<(string Text, double Size, bool Bold, Brush Brush), FormattedText> _staticText = [];
    private readonly Dictionary<(double X, double Width), Brush> _gradients = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMonitorDrawContext"/> class.
    /// </summary>
    /// <param name="palette">The theme-resolved brushes.</param>
    /// <param name="labels">The localized texts.</param>
    /// <param name="culture">Culture for number/date formatting and text shaping.</param>
    /// <param name="pixelsPerDip">DPI factor the text is measured for.</param>
    public SystemMonitorDrawContext(SystemMonitorPalette palette, SystemMonitorLabels labels, CultureInfo culture, double pixelsPerDip)
    {
        Palette = palette;
        Labels = labels;
        Culture = culture;
        PixelsPerDip = pixelsPerDip;
        Regular = new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        Bold = new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    }

    /// <summary>Gets the theme-resolved brushes.</summary>
    public SystemMonitorPalette Palette { get; }

    /// <summary>Gets the localized texts.</summary>
    public SystemMonitorLabels Labels { get; }

    /// <summary>Gets the formatting culture.</summary>
    public CultureInfo Culture { get; }

    /// <summary>Gets the DPI factor text is measured for.</summary>
    public double PixelsPerDip { get; }

    /// <summary>Gets a value indicating whether the world map is among the enabled blocks.</summary>
    public bool HasMap { get; init; }

    /// <summary>Gets a value indicating whether the address block shows the WAN line.</summary>
    public bool ShowWanIp { get; init; }

    /// <summary>Gets a value indicating whether the blocks draw their own cards; off for a widget window, whose frame is a panel's chrome.</summary>
    public bool DrawsCards { get; init; } = true;

    private Typeface Regular { get; }

    private Typeface Bold { get; }

    /// <summary>Creates a single-line text; the caller owns it (use <see cref="Label"/> for text that never changes).</summary>
    /// <param name="text">The text.</param>
    /// <param name="size">Font size, in design units.</param>
    /// <param name="brush">Frozen brush.</param>
    /// <param name="bold">Semibold weight.</param>
    /// <param name="maxWidth">Width after which the text is trimmed with an ellipsis.</param>
    /// <returns>The formatted text.</returns>
    public FormattedText Text(string text, double size, Brush brush, bool bold = false, double maxWidth = double.PositiveInfinity)
    {
        var formatted = new FormattedText(
            text,
            Culture,
            FlowDirection.LeftToRight,
            bold ? Bold : Regular,
            size,
            brush,
            PixelsPerDip)
        {
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        if (!double.IsInfinity(maxWidth))
        {
            formatted.MaxTextWidth = Math.Max(1, maxWidth);
        }

        return formatted;
    }

    /// <summary>Returns the cached, never-trimmed text of a label that does not change between redraws (<c>TOP CPU</c>, <c>UP</c>, …).</summary>
    /// <param name="text">The label.</param>
    /// <param name="size">Font size, in design units.</param>
    /// <param name="brush">Frozen brush.</param>
    /// <param name="bold">Semibold weight.</param>
    /// <returns>A shared formatted text; do not mutate it.</returns>
    public FormattedText Label(string text, double size, Brush brush, bool bold = false)
    {
        var key = (text, size, bold, brush);
        if (!_staticText.TryGetValue(key, out var formatted))
        {
            formatted = Text(text, size, brush, bold);
            _staticText[key] = formatted;
        }

        return formatted;
    }

    /// <summary>Returns the success-to-critical gradient for a bar at <paramref name="x"/> of <paramref name="width"/> (absolute design coordinates).</summary>
    /// <param name="x">Left edge of the full (empty) bar.</param>
    /// <param name="width">Full (empty) bar width.</param>
    /// <returns>A shared frozen brush.</returns>
    public Brush UsageGradient(double x, double width)
    {
        if (!_gradients.TryGetValue((x, width), out var brush))
        {
            var gradient = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point(x, 0),
                EndPoint = new Point(x + width, 0),
            };
            gradient.GradientStops.Add(new GradientStop(Palette.SuccessColor, 0));
            gradient.GradientStops.Add(new GradientStop(Palette.CautionColor, 0.6));
            gradient.GradientStops.Add(new GradientStop(Palette.CriticalColor, 1));
            gradient.Freeze();
            _gradients[(x, width)] = gradient;
            brush = gradient;
        }

        return brush;
    }

    /// <summary>Draws a usage bar (track plus gradient fill of <paramref name="fraction"/>) at <paramref name="bar"/>.</summary>
    /// <param name="dc">The drawing context.</param>
    /// <param name="bar">The full bar rectangle.</param>
    /// <param name="fraction">The 0..1 fill.</param>
    public void DrawBar(DrawingContext dc, Rect bar, double fraction)
    {
        dc.DrawRectangle(Palette.BarTrack, null, bar);
        var filled = Math.Clamp(fraction, 0, 1) * bar.Width;
        if (filled < 0.5)
        {
            return;
        }

        // The cached gradient is defined in absolute design coordinates for exactly this bar, so no per-draw transform.
        dc.DrawRectangle(UsageGradient(bar.X, bar.Width), null, new Rect(bar.X, bar.Y, filled, bar.Height));
    }
}
