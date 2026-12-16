using System.IO;
using System.Reflection;
using System.Windows.Media;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>
/// The static world map: Natural Earth 110m land (public domain, see THIRD_PARTY_NOTICES.md), pre-simplified and
/// equirectangular-projected offline into a compact path string (<c>Resources/Assets/WorldMap.path.txt</c>, an embedded
/// resource). Coordinates are in <see cref="Width"/> x <see cref="Height"/> map units: x = (longitude + 180) * 5,
/// y = (84 - latitude) * 5, so the strip covers 84°N to 58°S.
/// </summary>
internal static class WorldMapGeometry
{
    /// <summary>Width of the map, in map units.</summary>
    public const double Width = 1800;

    /// <summary>Height of the map, in map units.</summary>
    public const double Height = 710;

    private const string ResourceName = "DesktopOrganizer.UI.Resources.Assets.WorldMap.path.txt";

    private static readonly Lazy<Geometry?> Shared = new(Load);

    /// <summary>Gets the frozen land geometry, or <see langword="null"/> when the embedded asset cannot be read (the map is then left blank).</summary>
    public static Geometry? Land => Shared.Value;

    private static Geometry? Load()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
            if (stream is null)
            {
                return null;
            }

            using var reader = new StreamReader(stream);
            var geometry = Geometry.Parse(reader.ReadToEnd());
            geometry.Freeze();
            return geometry;
        }
        catch (Exception ex) when (ex is FormatException or IOException)
        {
            return null;
        }
    }
}
