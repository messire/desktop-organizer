using System.Globalization;

namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// LAN IPv4 address as last read by <see cref="LanIpSampler"/>.
/// </summary>
/// <param name="Address">IPv4 address in network byte order as laid out in memory; 0 = none.</param>
/// <param name="HasGateway"><see langword="true"/> when the address belongs to an adapter with a default gateway.</param>
internal readonly record struct LanIpAddress(uint Address, bool HasGateway)
{
    /// <summary>Gets a value indicating whether an address is known.</summary>
    public bool IsAvailable => Address != 0;

    /// <summary>Formats an address as dotted quad (allocates; call only when the value changed).</summary>
    /// <param name="address">Address in network byte order as laid out in memory.</param>
    public static string Format(uint address) =>
        string.Create(CultureInfo.InvariantCulture, $"{address & 0xFF}.{(address >> 8) & 0xFF}.{(address >> 16) & 0xFF}.{address >> 24}");
}
