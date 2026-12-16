namespace DesktopOrganizer.Services.Models.SystemMetrics;

/// <summary>
/// <c>ICMP_ECHO_REPLY</c> as written into the reply buffer of <c>IcmpSendEcho2</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct IcmpEchoReply
{
    /// <summary><c>IP_SUCCESS</c>.</summary>
    public const uint StatusSuccess = 0;

    /// <summary>Replying address (network byte order).</summary>
    public uint Address;

    /// <summary><c>IP_STATUS</c> of the reply.</summary>
    public uint Status;

    /// <summary>Round-trip time in milliseconds.</summary>
    public uint RoundTripTime;

    /// <summary>Size of the echoed data.</summary>
    public ushort DataSize;

    /// <summary>Reserved.</summary>
    public ushort Reserved;

    /// <summary>Pointer to the echoed data.</summary>
    public nint Data;

    // IP_OPTION_INFORMATION Options follows; not read.
}
