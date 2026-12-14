using System.Diagnostics;
using DesktopOrganizer.Services.Models.SystemMetrics;

namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// Top-10 processes by GPU via PDH <c>\GPU Engine(*)\Utilization Percentage</c> — the method chosen by gate G0
/// (docs/PLANS/system-monitor-g0-results.md: 0.6–0.9 ms per call; D3DKMT failed on Windows 11 build 26300 and is
/// not ported). Instance names look like <c>pid_1234_luid_0x…_phys_0_eng_3_engtype_3D</c>; the value of a process
/// is the maximum over its engine instances. The formatted array goes into one reused unmanaged buffer (grows on
/// <c>PDH_MORE_DATA</c>); per-PID aggregation uses a fixed open-addressing table cleared every pass.
/// </summary>
/// <remarks>
/// <para>
/// The PDH query is opened lazily on the first <see cref="Sample"/> (sampling thread, never the UI thread);
/// that pass only primes the rate counter. When opening fails, or after <see cref="MaxConsecutiveFailures"/>
/// failed passes in a row, the query is closed and reopened no more often than every <see cref="RetryInterval"/>.
/// Every failed pass clears <see cref="TopGpu"/>.
/// </para>
/// <para>
/// Names come from the optional <see cref="ProcessSampler"/> snapshot; the service must sample it in the same
/// tick, before this sampler. Without it (or for PIDs missing from it) the names stay empty.
/// MANUAL VERIFY (Win10/Win11): machines without a GPU driver exposing the "GPU Engine" counter set (expect an
/// empty list, no exception), hybrid iGPU + dGPU laptops.
/// </para>
/// </remarks>
internal sealed unsafe class GpuPdhSampler : ISystemMetricsSampler
{
    /// <summary>Number of entries in the top list.</summary>
    public const int TopCount = 10;

    /// <summary>Failed passes in a row after which the query is reopened.</summary>
    public const int MaxConsecutiveFailures = 15;

    /// <summary>English counter path (locale independent through <c>PdhAddEnglishCounterW</c>).</summary>
    public const string CounterPath = @"\GPU Engine(*)\Utilization Percentage";

    private const int PdhMoreData = unchecked((int)0x800007D2);
    private const int PidTableSize = 8192; // power of two, ≥ 2 × ProcessSampler.MaxProcesses
    private const uint InitialBufferSize = 256 * 1024;
    private const uint MaxBufferSize = 64 * 1024 * 1024;
    private const int MaxGrowAttempts = 8;

    private readonly ISystemMetricsApi _api;
    private readonly ProcessSampler? _processes;
    private readonly long[] _pidKeys = new long[PidTableSize];
    private readonly double[] _pidValues = new double[PidTableSize];
    private readonly int[] _usedBuckets = new int[PidTableSize];
    private int _usedCount;
    private nint _query;
    private nint _counter;
    private bool _opened;
    private long _nextOpenTimestamp;
    private bool _openAttempted;
    private int _consecutiveFailures;
    private byte* _buffer;
    private uint _bufferSize;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="GpuPdhSampler"/> class.
    /// </summary>
    /// <param name="api">Native layer.</param>
    /// <param name="processes">Process sampler that supplies image names, or <see langword="null"/>.</param>
    public GpuPdhSampler(ISystemMetricsApi api, ProcessSampler? processes)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        _processes = processes;
        Array.Fill(_pidKeys, -1);
        _bufferSize = InitialBufferSize;
        _buffer = (byte*)NativeMemory.Alloc(_bufferSize);
    }

    /// <summary>Gets the minimum delay between two attempts to (re)open the PDH query.</summary>
    public static TimeSpan RetryInterval => TimeSpan.FromSeconds(60);

    /// <inheritdoc />
    public TimeSpan Period => TimeSpan.FromSeconds(2);

    /// <summary>Gets the top processes by GPU utilisation (0..1, max over the process's engines).</summary>
    public TopList TopGpu { get; } = new(TopCount);

    /// <summary>Gets a value indicating whether <see cref="TopGpu"/> holds a measured pass (it may still be empty: idle GPU).</summary>
    public bool HasValue { get; private set; }

    /// <summary>Gets a value indicating whether the PDH query is currently open.</summary>
    public bool IsOpen => _opened;

    /// <summary>Gets the number of failed passes since construction (diagnostics).</summary>
    public long Failures { get; private set; }

    /// <summary>Gets the number of engine instances in the latest successful pass (diagnostics).</summary>
    public int LastInstances { get; private set; }

    /// <summary>Gets the current buffer size in bytes (diagnostics/tests).</summary>
    public uint BufferSize => _bufferSize;

    /// <inheritdoc />
    public void Sample(long timestamp)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_opened)
        {
            if (_openAttempted && timestamp < _nextOpenTimestamp)
            {
                return;
            }

            _openAttempted = true;
            _nextOpenTimestamp = timestamp + (long)(RetryInterval.TotalSeconds * Stopwatch.Frequency);
            TryOpen();
            return; // the opening collect only primes the rate counter
        }

        if (!CollectAndAggregate())
        {
            Failures++;
            ClearPublished();
            if (++_consecutiveFailures >= MaxConsecutiveFailures)
            {
                Close();
                _nextOpenTimestamp = timestamp + (long)(RetryInterval.TotalSeconds * Stopwatch.Frequency);
            }

            return;
        }

        _consecutiveFailures = 0;
        HasValue = true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Close();
        NativeMemory.Free(_buffer);
        _buffer = null;
        _bufferSize = 0;
    }

    /// <summary>Parses the digits after a leading <c>pid_</c>; -1 when the name does not match.</summary>
    private static long ParsePid(ReadOnlySpan<char> name)
    {
        if (name.Length < 5 || name[0] != 'p' || name[1] != 'i' || name[2] != 'd' || name[3] != '_')
        {
            return -1;
        }

        long pid = 0;
        var i = 4;
        while (i < name.Length && i < 14 && name[i] >= '0' && name[i] <= '9')
        {
            pid = (pid * 10) + (name[i] - '0');
            i++;
        }

        return i == 4 ? -1 : pid;
    }

    private void TryOpen()
    {
        _consecutiveFailures = 0;
        if (_api.PdhOpenQuery(out var query) != 0 || query == 0)
        {
            Failures++;
            return;
        }

        if (_api.PdhAddEnglishCounter(query, CounterPath, out var counter) != 0 || counter == 0
            || _api.PdhCollectQueryData(query) != 0)
        {
            _ = _api.PdhCloseQuery(query);
            Failures++;
            return;
        }

        _query = query;
        _counter = counter;
        _opened = true;
    }

    private void Close()
    {
        if (_opened)
        {
            _ = _api.PdhCloseQuery(_query);
        }

        _opened = false;
        _query = 0;
        _counter = 0;
        ClearPublished();
    }

    private void ClearPublished()
    {
        HasValue = false;
        LastInstances = 0;
        TopGpu.Clear();
        ClearPidTable();
    }

    private bool CollectAndAggregate()
    {
        if (_api.PdhCollectQueryData(_query) != 0)
        {
            return false;
        }

        var status = _api.PdhGetFormattedCounterArrayDouble(_counter, new Span<byte>(_buffer, (int)_bufferSize), out var required, out var items);
        for (var attempt = 0; attempt < MaxGrowAttempts && status == PdhMoreData; attempt++)
        {
            var newSize = _bufferSize;
            do
            {
                newSize = newSize >= MaxBufferSize / 2 ? MaxBufferSize : newSize * 2;
            }
            while (newSize < required && newSize < MaxBufferSize);

            if (newSize == _bufferSize)
            {
                return false; // at the cap
            }

            // Allocate before freeing: an allocation failure must not leave a dangling buffer.
            var candidate = (byte*)NativeMemory.Alloc(newSize);
            NativeMemory.Free(_buffer);
            _buffer = candidate;
            _bufferSize = newSize;
            status = _api.PdhGetFormattedCounterArrayDouble(_counter, new Span<byte>(_buffer, (int)_bufferSize), out required, out items);
        }

        if (status != 0)
        {
            return false;
        }

        ClearPidTable();
        TopGpu.Clear();
        var itemBytes = (ulong)items * (ulong)sizeof(PdhCounterValueItem);
        if (itemBytes > _bufferSize)
        {
            return false;
        }

        var start = (nint)_buffer;
        var end = start + (nint)_bufferSize;
        var item = (PdhCounterValueItem*)_buffer;
        for (var i = 0; i < items; i++, item++)
        {
            var cstatus = item->Value.CStatus;
            if (cstatus != PdhCounterValueItem.StatusValidData && cstatus != PdhCounterValueItem.StatusNewData)
            {
                continue;
            }

            var name = item->Name;
            if (name < start || name >= end)
            {
                continue;
            }

            var pid = ParsePid(new ReadOnlySpan<char>((void*)name, (int)Math.Min(32, (end - name) / 2)));
            if (pid >= 0)
            {
                Max(pid, Math.Max(0, item->Value.DoubleValue) / 100.0);
            }
        }

        LastInstances = (int)items;
        for (var i = 0; i < _usedCount; i++)
        {
            var b = _usedBuckets[i];
            if (_pidValues[b] > 0)
            {
                TopGpu.Offer(Math.Min(1.0, _pidValues[b]), -1, _pidKeys[b]);
            }
        }

        for (var i = 0; i < TopGpu.Count; i++)
        {
            if (_processes is null)
            {
                TopGpu.SetName(i, default);
            }
            else
            {
                _processes.CopyNameByPid(TopGpu.PidAt(i), TopGpu, i);
            }
        }

        return true;
    }

    private void ClearPidTable()
    {
        for (var i = 0; i < _usedCount; i++)
        {
            _pidKeys[_usedBuckets[i]] = -1;
        }

        _usedCount = 0;
    }

    private void Max(long pid, double value)
    {
        const int mask = PidTableSize - 1;
        var b = (int)(((ulong)pid * 0x9E3779B97F4A7C15UL) >> 40) & mask;
        while (true)
        {
            var key = _pidKeys[b];
            if (key == pid)
            {
                if (value > _pidValues[b])
                {
                    _pidValues[b] = value;
                }

                return;
            }

            if (key < 0)
            {
                if (_usedCount >= PidTableSize / 2)
                {
                    return; // saturated; never expected below ProcessSampler.MaxProcesses distinct PIDs
                }

                _pidKeys[b] = pid;
                _pidValues[b] = value;
                _usedBuckets[_usedCount++] = b;
                return;
            }

            b = (b + 1) & mask;
        }
    }
}
