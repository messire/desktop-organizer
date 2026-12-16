namespace DesktopOrganizer.Services.Models.SystemMetrics;

/// <summary>
/// Prefix of <c>IP_ADAPTER_UNICAST_ADDRESS_LH</c> (alignment union, <c>Next</c>, <c>SOCKET_ADDRESS</c>).
/// <see cref="SocketAddress"/> points to a <c>SOCKADDR</c>; for <c>AF_INET</c> the IPv4 address is the
/// 4 bytes at offset 4 (<c>sockaddr_in.sin_addr</c>, network byte order).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct IpAdapterUnicastAddress
{
    /// <summary><c>AF_INET</c>.</summary>
    public const ushort AddressFamilyInet = 2;

    /// <summary>Alignment union (<c>Length</c> + <c>Flags</c>).</summary>
    public ulong Alignment;

    /// <summary>Next unicast address, or zero.</summary>
    public nint Next;

    /// <summary><c>SOCKET_ADDRESS.lpSockaddr</c>.</summary>
    public nint SocketAddress;

    /// <summary><c>SOCKET_ADDRESS.iSockaddrLength</c>.</summary>
    public int SocketAddressLength;
}
