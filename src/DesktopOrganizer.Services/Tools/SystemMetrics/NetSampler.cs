using System.Diagnostics;
using DesktopOrganizer.Services.Models.SystemMetrics;

namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// Network throughput: <see cref="ISystemMetricsApi.GetInterfaceTable"/> every <see cref="RescanInterval"/> selects
/// the active interfaces (oper status Up, hardware interface, not a filter or loopback), then
/// <see cref="ISystemMetricsApi.GetInterfaceEntry"/> every pass reads only those. A counter that went backwards
/// (wrap or reset) contributes a zero delta for that pass; an interface whose entry query fails loses its
/// priming and brings the next scan forward to at most <see cref="FailureRescanDelay"/>. Steady state allocates nothing.
/// </summary>
internal sealed class NetSampler : ISystemMetricsSampler
{
    /// <summary>Maximum number of selected interfaces.</summary>
    public const int MaxInterfaces = 8;

    /// <summary>Maximum number of rows read from the interface table (filters and virtual adapters included).</summary>
    public const int MaxTableRows = 256;

    private readonly ISystemMetricsApi _api;
    private readonly NetworkInterfaceRow[] _table = new NetworkInterfaceRow[MaxTableRows];
    private readonly ulong[] _luids = new ulong[MaxInterfaces];
    private readonly ulong[] _lastIn = new ulong[MaxInterfaces];
    private readonly ulong[] _lastOut = new ulong[MaxInterfaces];
    private readonly bool[] _primed = new bool[MaxInterfaces];
    private readonly ulong[] _scratchLuids = new ulong[MaxInterfaces];
    private readonly ulong[] _scratchIn = new ulong[MaxInterfaces];
    private readonly ulong[] _scratchOut = new ulong[MaxInterfaces];
    private readonly bool[] _scratchPrimed = new bool[MaxInterfaces];
    private int _interfaceCount;
    private bool _scanned;
    private long _nextRescanTimestamp;
    private bool _hasLastTimestamp;
    private long _lastTimestamp;

    /// <summary>
    /// Initializes a new instance of the <see cref="NetSampler"/> class.
    /// </summary>
    /// <param name="api">Native layer.</param>
    public NetSampler(ISystemMetricsApi api)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
    }

    /// <summary>Gets the interval between two interface-table scans.</summary>
    public static TimeSpan RescanInterval => TimeSpan.FromSeconds(60);

    /// <summary>Gets the delay after which a failed entry query brings the next interface-table scan forward.</summary>
    public static TimeSpan FailureRescanDelay => TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public TimeSpan Period => TimeSpan.FromSeconds(1);

    /// <summary>Gets the latest throughput.</summary>
    public NetThroughput Latest { get; private set; }

    /// <summary>Gets the number of interface-table scans since construction (diagnostics/tests).</summary>
    public int Rescans { get; private set; }

    /// <summary>Gets the number of failed entry queries since construction (diagnostics).</summary>
    public long EntryFailures { get; private set; }

    /// <inheritdoc />
    public void Sample(long timestamp)
    {
        if (!_scanned || timestamp >= _nextRescanTimestamp)
        {
            Rescan();
            _scanned = true;
            _nextRescanTimestamp = timestamp + (long)(RescanInterval.TotalSeconds * Stopwatch.Frequency);
        }

        var seconds = _hasLastTimestamp ? (double)(timestamp - _lastTimestamp) / Stopwatch.Frequency : 0;
        _lastTimestamp = timestamp;
        _hasLastTimestamp = true;

        ulong down = 0;
        ulong up = 0;
        var measured = 0;
        for (var i = 0; i < _interfaceCount; i++)
        {
            if (_api.GetInterfaceEntry(_luids[i], out var row) != 0)
            {
                EntryFailures++;
                _primed[i] = false;
                _nextRescanTimestamp = Math.Min(_nextRescanTimestamp, timestamp + (long)(FailureRescanDelay.TotalSeconds * Stopwatch.Frequency));
                continue;
            }

            if (_primed[i])
            {
                down += row.InOctets >= _lastIn[i] ? row.InOctets - _lastIn[i] : 0;
                up += row.OutOctets >= _lastOut[i] ? row.OutOctets - _lastOut[i] : 0;
                measured++;
            }

            _lastIn[i] = row.InOctets;
            _lastOut[i] = row.OutOctets;
            _primed[i] = true;
        }

        Latest = seconds > 0 && measured > 0
            ? new NetThroughput(down / seconds, up / seconds, measured, true)
            : new NetThroughput(0, 0, measured, false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // Managed buffers only; nothing to release.
    }

    private static bool IsSelectable(in NetworkInterfaceRow row)
        => row.OperStatus == NetworkInterfaceRow.OperStatusUp
           && row.Type != NetworkInterfaceRow.TypeSoftwareLoopback
           && (row.Flags & NetworkInterfaceRow.FlagHardwareInterface) != 0
           && (row.Flags & NetworkInterfaceRow.FlagFilterInterface) == 0;

    private void Rescan()
    {
        Rescans++;
        if (_api.GetInterfaceTable(_table, out var count) != 0)
        {
            return; // keep the previous selection; the next periodic scan retries
        }

        var n = 0;
        for (var i = 0; i < count && n < MaxInterfaces; i++)
        {
            ref readonly var r = ref _table[i];
            if (!IsSelectable(r))
            {
                continue;
            }

            // Keep deltas continuous across rescans for interfaces that stay selected.
            var prev = IndexOf(r.InterfaceLuid);
            _scratchLuids[n] = r.InterfaceLuid;
            _scratchIn[n] = prev >= 0 ? _lastIn[prev] : 0;
            _scratchOut[n] = prev >= 0 ? _lastOut[prev] : 0;
            _scratchPrimed[n] = prev >= 0 && _primed[prev];
            n++;
        }

        Array.Copy(_scratchLuids, _luids, n);
        Array.Copy(_scratchIn, _lastIn, n);
        Array.Copy(_scratchOut, _lastOut, n);
        Array.Copy(_scratchPrimed, _primed, n);
        _interfaceCount = n;
    }

    private int IndexOf(ulong luid)
    {
        for (var k = 0; k < _interfaceCount; k++)
        {
            if (_luids[k] == luid)
            {
                return k;
            }
        }

        return -1;
    }
}
