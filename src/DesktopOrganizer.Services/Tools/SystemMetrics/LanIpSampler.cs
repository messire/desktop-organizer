using DesktopOrganizer.Services.Models.SystemMetrics;

namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// LAN IPv4 from <see cref="ISystemMetricsApi.GetAdaptersAddresses"/> (<c>AF_INET</c>, gateways included) into a
/// reused unmanaged buffer (grows on <c>ERROR_BUFFER_OVERFLOW</c>). The first Up, non-loopback adapter with a
/// default gateway wins; otherwise the first Up adapter with an IPv4 address. Every pointer of the returned list
/// is checked to lie inside the buffer before it is followed. A failed query clears <see cref="Latest"/>.
/// </summary>
internal sealed unsafe class LanIpSampler : ISystemMetricsSampler
{
    private const uint ErrorBufferOverflow = 111;
    private const uint GaaFlagSkipAnycast = 0x0002;
    private const uint GaaFlagSkipMulticast = 0x0004;
    private const uint GaaFlagSkipDnsServer = 0x0008;
    private const uint GaaFlagSkipFriendlyName = 0x0020;
    private const uint GaaFlagIncludeGateways = 0x0080;
    private const uint QueryFlags = GaaFlagSkipAnycast | GaaFlagSkipMulticast | GaaFlagSkipDnsServer | GaaFlagSkipFriendlyName | GaaFlagIncludeGateways;
    private const uint InitialBufferSize = 16 * 1024;
    private const uint MaxBufferSize = 4 * 1024 * 1024;
    private const int MaxAttempts = 4;
    private const int MaxListLength = 1024; // guards against a cyclic list

    private readonly ISystemMetricsApi _api;
    private byte* _buffer;
    private uint _bufferSize;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="LanIpSampler"/> class.
    /// </summary>
    /// <param name="api">Native layer.</param>
    public LanIpSampler(ISystemMetricsApi api)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        _bufferSize = InitialBufferSize;
        _buffer = (byte*)NativeMemory.Alloc(_bufferSize);
    }

    /// <inheritdoc />
    public TimeSpan Period => TimeSpan.FromSeconds(60);

    /// <summary>Gets the latest address (<see cref="LanIpAddress.IsAvailable"/> is <see langword="false"/> when none).</summary>
    public LanIpAddress Latest { get; private set; }

    /// <summary>Gets the Win32 result of the latest query (diagnostics).</summary>
    public uint LastError { get; private set; }

    /// <inheritdoc />
    public void Sample(long timestamp)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        uint result = 0;
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            result = _api.GetAdaptersAddresses(IpAdapterUnicastAddress.AddressFamilyInet, QueryFlags, new Span<byte>(_buffer, (int)_bufferSize), out var required);
            if (result != ErrorBufferOverflow)
            {
                break;
            }

            var newSize = Math.Min(MaxBufferSize, Math.Max(required, _bufferSize * 2));
            if (newSize <= _bufferSize)
            {
                break;
            }

            // Allocate before freeing: an allocation failure must not leave a dangling buffer.
            var candidate = (byte*)NativeMemory.Alloc(newSize);
            NativeMemory.Free(_buffer);
            _buffer = candidate;
            _bufferSize = newSize;
        }

        LastError = result;
        Latest = result == 0 ? Parse() : default;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NativeMemory.Free(_buffer);
        _buffer = null;
        _bufferSize = 0;
    }

    private bool Contains(nint pointer, int size)
    {
        var start = (nint)_buffer;
        return pointer >= start && pointer + size <= start + (nint)_bufferSize;
    }

    private LanIpAddress Parse()
    {
        uint fallback = 0;
        var adapter = (nint)_buffer;
        for (var guard = 0; adapter != 0 && guard < MaxListLength; guard++)
        {
            if (!Contains(adapter, sizeof(IpAdapterAddresses)))
            {
                break;
            }

            var a = (IpAdapterAddresses*)adapter;
            if (a->OperStatus == NetworkInterfaceRow.OperStatusUp && a->IfType != NetworkInterfaceRow.TypeSoftwareLoopback)
            {
                var ip = FirstIpv4(a->FirstUnicastAddress);
                if (ip != 0 && a->FirstGatewayAddress != 0)
                {
                    return new LanIpAddress(ip, true);
                }

                if (ip != 0 && fallback == 0)
                {
                    fallback = ip;
                }
            }

            adapter = a->Next;
        }

        return new LanIpAddress(fallback, false);
    }

    private uint FirstIpv4(nint unicast)
    {
        for (var guard = 0; unicast != 0 && guard < MaxListLength; guard++)
        {
            if (!Contains(unicast, sizeof(IpAdapterUnicastAddress)))
            {
                return 0;
            }

            var u = (IpAdapterUnicastAddress*)unicast;

            // sockaddr_in: ushort sin_family; ushort sin_port; in_addr sin_addr (4 bytes).
            var sockaddr = u->SocketAddress;
            if (sockaddr != 0 && Contains(sockaddr, 8) && *(ushort*)sockaddr == IpAdapterUnicastAddress.AddressFamilyInet)
            {
                return *(uint*)(sockaddr + 4);
            }

            unicast = u->Next;
        }

        return 0;
    }
}
