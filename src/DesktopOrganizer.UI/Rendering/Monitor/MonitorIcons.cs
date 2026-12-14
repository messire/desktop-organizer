using System.Windows.Media;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>
/// The small line-art icons in the headers of the top lists (processor chip, graphics card, memory module): simple
/// vector geometry in a 14 x 14 box, built once and frozen, drawn with the palette's icon pen.
/// </summary>
internal static class MonitorIcons
{
    /// <summary>Side of the icon box, in design units.</summary>
    public const double Size = 14;

    /// <summary>Gets the processor chip: a square with pins on every side.</summary>
    public static Geometry Cpu { get; } = Build("M 3.5,3.5 H 10.5 V 10.5 H 3.5 Z M 5.5,0.5 V 3.5 M 8.5,0.5 V 3.5 M 5.5,10.5 V 13.5 M 8.5,10.5 V 13.5 M 0.5,5.5 H 3.5 M 0.5,8.5 H 3.5 M 10.5,5.5 H 13.5 M 10.5,8.5 H 13.5");

    /// <summary>Gets the graphics card: a board with a fan and a bracket.</summary>
    public static Geometry Gpu { get; } = Build("M 0.5,2.5 V 11.5 M 0.5,3.5 H 13.5 V 10.5 H 0.5 M 4.5,7 A 2.2,2.2 0 1 0 8.9,7 A 2.2,2.2 0 1 0 4.5,7 M 11,5.5 H 12 M 11,8.5 H 12");

    /// <summary>Gets the memory module: a long board with chips and contacts.</summary>
    public static Geometry Ram { get; } = Build("M 0.5,3.5 H 13.5 V 9.5 H 0.5 Z M 3,5.5 V 7.5 M 5.5,5.5 V 7.5 M 8,5.5 V 7.5 M 10.5,5.5 V 7.5 M 2,9.5 V 11.5 M 4,9.5 V 11.5 M 6,9.5 V 11.5 M 8,9.5 V 11.5 M 10,9.5 V 11.5 M 12,9.5 V 11.5");

    private static Geometry Build(string path)
    {
        var geometry = Geometry.Parse(path);
        geometry.Freeze();
        return geometry;
    }
}
