using System.Globalization;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>Number formatting shared by the monitor's blocks.</summary>
internal static class SystemMonitorFormat
{
    /// <summary>Formats a byte count as <c>1.2 GB</c> (one decimal from KB up, the unit from <paramref name="units"/>).</summary>
    /// <param name="bytes">The value, in bytes.</param>
    /// <param name="units">Unit suffixes: B, KB, MB, GB, TB.</param>
    /// <param name="culture">Culture of the decimal separator.</param>
    /// <returns>The text.</returns>
    public static string Bytes(double bytes, IReadOnlyList<string> units, CultureInfo culture)
    {
        var value = Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Count - 1)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString(unit == 0 ? "0" : "0.0", culture) + " " + units[unit];
    }

    /// <summary>Formats a 0..1 fraction as <c>12.3 %</c>.</summary>
    /// <param name="fraction">The fraction.</param>
    /// <param name="culture">Culture of the decimal separator.</param>
    /// <returns>The text.</returns>
    public static string Percent(double fraction, CultureInfo culture)
        => (Math.Clamp(fraction, 0, 1) * 100).ToString("0.0", culture) + " %";

    /// <summary>Quantizes a 0..1 fraction to a tenth of a percent (the resolution the lists display).</summary>
    /// <param name="fraction">The fraction.</param>
    /// <returns>Tenths of a percent, 0..1000.</returns>
    public static int Tenths(double fraction) => (int)Math.Round(Math.Clamp(fraction, 0, 1) * 1000);
}
