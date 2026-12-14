using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using static SysmonProbe.NativeMethods;

namespace SysmonProbe.Samplers;

/// <summary>
/// LAN IPv4 from GetAdaptersAddresses(AF_INET, include gateways) every 60 s into a reused native buffer.
/// The first Up, non-loopback adapter that has a default gateway wins; otherwise the first Up adapter.
/// The address is stored as a <see cref="uint"/> and formatted only at report time.
/// Offsets are those of IP_ADAPTER_ADDRESSES_LH / IP_ADAPTER_UNICAST_ADDRESS_LH on 64-bit Windows.
/// </summary>
internal sealed unsafe class LanIpSampler : ISampler
{
    private const int OffNext = 8;
    private const int OffFirstUnicast = 24;
    private const int OffIfType = 100;
    private const int OffOperStatus = 104;
    private const int OffFirstGateway = 208;
    private const int OffUnicastNext = 8;
    private const int OffUnicastSockaddr = 16;

    private byte* buffer;
    private uint bufferSize;
    private bool disposed;

    public LanIpSampler(int steadyCalls)
    {
        this.Stats = new SamplerStats(steadyCalls);
        this.bufferSize = 16 * 1024;
        this.buffer = (byte*)NativeMemory.Alloc(this.bufferSize);
    }

    public string Name => "lan";

    public int PeriodSeconds => 60;

    public bool ExcludedFromAllocationGate => false;

    public SamplerStats Stats { get; }

    /// <summary>Gets the IPv4 address in network byte order as laid out in memory (0 = none).</summary>
    public uint Address { get; private set; }

    public bool HasGateway { get; private set; }

    public uint LastError { get; private set; }

    public void Sample(long nowTicks)
    {
        const uint flags = GaaFlagSkipAnycast | GaaFlagSkipMulticast | GaaFlagSkipDnsServer | GaaFlagSkipFriendlyName | GaaFlagIncludeGateways;
        uint result = 0;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var size = this.bufferSize;
            result = GetAdaptersAddresses(AfInet, flags, 0, this.buffer, &size);
            if (result != ErrorBufferOverflow)
            {
                break;
            }

            NativeMemory.Free(this.buffer);
            this.bufferSize = Math.Max(size, this.bufferSize * 2);
            this.buffer = (byte*)NativeMemory.Alloc(this.bufferSize);
        }

        this.LastError = result;
        if (result != ErrorSuccess)
        {
            return;
        }

        uint fallback = 0;
        uint chosen = 0;
        for (var a = this.buffer; a != null; a = *(byte**)(a + OffNext))
        {
            if (*(uint*)(a + OffOperStatus) != IfOperStatusUp || *(uint*)(a + OffIfType) == IfTypeSoftwareLoopback)
            {
                continue;
            }

            var ip = FirstIpv4(*(byte**)(a + OffFirstUnicast));
            if (ip == 0)
            {
                continue;
            }

            if (*(nint*)(a + OffFirstGateway) != 0)
            {
                chosen = ip;
                break;
            }

            if (fallback == 0)
            {
                fallback = ip;
            }
        }

        this.HasGateway = chosen != 0;
        this.Address = chosen != 0 ? chosen : fallback;
    }

    public void AppendValues(StringBuilder sb)
    {
        sb.Append("lan=").Append(this.Address == 0 ? "n/a" : FormatIpv4(this.Address))
          .Append(this.HasGateway ? " (gateway adapter)" : string.Empty)
          .Append(" lastError=").Append(this.LastError.ToString(CultureInfo.InvariantCulture));
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        NativeMemory.Free(this.buffer);
        this.buffer = null;
    }

    public static string FormatIpv4(uint address) =>
        string.Create(CultureInfo.InvariantCulture, $"{address & 0xFF}.{(address >> 8) & 0xFF}.{(address >> 16) & 0xFF}.{address >> 24}");

    private static uint FirstIpv4(byte* unicast)
    {
        for (var u = unicast; u != null; u = *(byte**)(u + OffUnicastNext))
        {
            var sockaddr = *(byte**)(u + OffUnicastSockaddr);
            if (sockaddr != null && *(ushort*)sockaddr == AfInet)
            {
                return *(uint*)(sockaddr + 4);
            }
        }

        return 0;
    }
}
