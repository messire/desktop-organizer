namespace DesktopOrganizer.Services.Abstractions;

/// <summary>An approximate position on the globe, in degrees (WGS 84): the system monitor's "you are here" dot.</summary>
/// <param name="Latitude">Latitude, -90 (south) to 90 (north).</param>
/// <param name="Longitude">Longitude, -180 (west) to 180 (east).</param>
public readonly record struct GeoPoint(double Latitude, double Longitude)
{
    /// <summary>Whether both coordinates are finite and inside their ranges.</summary>
    /// <param name="latitude">The latitude.</param>
    /// <param name="longitude">The longitude.</param>
    /// <returns><see langword="true"/> for a usable position.</returns>
    public static bool IsValid(double latitude, double longitude)
        => double.IsFinite(latitude) && double.IsFinite(longitude)
           && latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180;
}
