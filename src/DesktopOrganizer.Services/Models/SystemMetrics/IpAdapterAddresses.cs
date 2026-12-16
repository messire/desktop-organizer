namespace DesktopOrganizer.Services.Models.SystemMetrics;

/// <summary>
/// Prefix of <c>IP_ADAPTER_ADDRESSES_LH</c> up to <see cref="FirstGatewayAddress"/> (the rest is not read).
/// Pointer fields are <see cref="nint"/> so the sequential layout is right for both bitnesses
/// (64-bit: <see cref="IfType"/> at 100, <see cref="OperStatus"/> at 104, <see cref="FirstGatewayAddress"/> at 208).
/// Only ever read through a pointer into the buffer <c>GetAdaptersAddresses</c> filled; never allocated by size.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct IpAdapterAddresses
{
    /// <summary>Alignment union (<c>Length</c> + <c>IfIndex</c>).</summary>
    public ulong Alignment;

    /// <summary>Next adapter in the list, or zero.</summary>
    public nint Next;

    /// <summary>Adapter name (ANSI).</summary>
    public nint AdapterName;

    /// <summary>First <see cref="IpAdapterUnicastAddress"/>, or zero.</summary>
    public nint FirstUnicastAddress;

    /// <summary>First anycast address.</summary>
    public nint FirstAnycastAddress;

    /// <summary>First multicast address.</summary>
    public nint FirstMulticastAddress;

    /// <summary>First DNS server address.</summary>
    public nint FirstDnsServerAddress;

    /// <summary>DNS suffix.</summary>
    public nint DnsSuffix;

    /// <summary>Description.</summary>
    public nint Description;

    /// <summary>Friendly name.</summary>
    public nint FriendlyName;

    /// <summary>Physical (MAC) address.</summary>
    public fixed byte PhysicalAddress[8];

    /// <summary>Length of the physical address.</summary>
    public uint PhysicalAddressLength;

    /// <summary>Adapter flags.</summary>
    public uint Flags;

    /// <summary>MTU.</summary>
    public uint Mtu;

    /// <summary><c>IFTYPE</c> (see <see cref="NetworkInterfaceRow.TypeSoftwareLoopback"/>).</summary>
    public uint IfType;

    /// <summary><c>IF_OPER_STATUS</c> (see <see cref="NetworkInterfaceRow.OperStatusUp"/>).</summary>
    public uint OperStatus;

    /// <summary>IPv6 interface index.</summary>
    public uint Ipv6IfIndex;

    /// <summary>Zone indices.</summary>
    public fixed uint ZoneIndices[16];

    /// <summary>First prefix.</summary>
    public nint FirstPrefix;

    /// <summary>Transmit link speed.</summary>
    public ulong TransmitLinkSpeed;

    /// <summary>Receive link speed.</summary>
    public ulong ReceiveLinkSpeed;

    /// <summary>First WINS server address.</summary>
    public nint FirstWinsServerAddress;

    /// <summary>First default gateway address (requires <c>GAA_FLAG_INCLUDE_GATEWAYS</c>), or zero.</summary>
    public nint FirstGatewayAddress;
}
