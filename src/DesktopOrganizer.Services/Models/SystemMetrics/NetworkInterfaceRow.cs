namespace DesktopOrganizer.Services.Models.SystemMetrics;

/// <summary>
/// The subset of <c>MIB_IF_ROW2</c> the network sampler reads, copied out of the native row by
/// <see cref="ISystemMetricsApi"/> so the 1352-byte native structure never leaves the native layer.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NetworkInterfaceRow
{
    /// <summary><c>IF_TYPE_SOFTWARE_LOOPBACK</c>.</summary>
    public const uint TypeSoftwareLoopback = 24;

    /// <summary><c>IfOperStatusUp</c>.</summary>
    public const uint OperStatusUp = 1;

    /// <summary><c>InterfaceAndOperStatusFlags.HardwareInterface</c> bit.</summary>
    public const byte FlagHardwareInterface = 0x01;

    /// <summary><c>InterfaceAndOperStatusFlags.FilterInterface</c> bit.</summary>
    public const byte FlagFilterInterface = 0x02;

    /// <summary><c>NET_LUID</c> of the interface (stable identity used by <c>GetIfEntry2</c>).</summary>
    public ulong InterfaceLuid;

    /// <summary><c>IFTYPE</c> of the interface.</summary>
    public uint Type;

    /// <summary><c>IF_OPER_STATUS</c> of the interface.</summary>
    public uint OperStatus;

    /// <summary>The <c>InterfaceAndOperStatusFlags</c> bit field (first byte).</summary>
    public byte Flags;

    /// <summary>Cumulative received octets.</summary>
    public ulong InOctets;

    /// <summary>Cumulative sent octets.</summary>
    public ulong OutOctets;
}
