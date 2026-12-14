using System.Diagnostics;
using DesktopOrganizer.Services.Models.SystemMetrics;

namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// Top-10 processes by CPU and by RAM from <see cref="ISystemMetricsApi.QueryProcessInformation"/> (no
/// <c>Process</c> API, no WMI). The snapshot goes into one reused unmanaged buffer that grows ×2 on
/// <c>STATUS_INFO_LENGTH_MISMATCH</c>; the old buffer is replaced only after a query into the new one succeeded.
/// Per-process CPU deltas are keyed by (PID, CreateTime) in <see cref="ProcessKeyMap"/>, so a reused PID never
/// inherits another process's history. Image names stay pointers into the snapshot; only the winners' names are
/// copied into <see cref="TopList"/>'s char buffers. Steady state allocates nothing.
/// </summary>
/// <remarks>
/// CPU share is normalised to the whole machine like Task Manager: Δ(kernel + user) / (wall × logical CPUs).
/// RAM is the private working set (Task Manager's "Memory" column). A failed query clears every published value
/// and every reference into the snapshot (<see cref="LiveCount"/> = 0) — dependants such as
/// <see cref="GpuPdhSampler"/> then see an empty pass instead of stale slots; the per-key CPU history is kept, so
/// the next successful pass reports the average since the last good one.
/// </remarks>
internal sealed unsafe class ProcessSampler : ISystemMetricsSampler
{
    /// <summary>Maximum number of tracked processes; further processes are ignored (see <see cref="ProcessKeyMap.Overflow"/>).</summary>
    public const int MaxProcesses = 4096;

    /// <summary>Number of entries in each top list.</summary>
    public const int TopCount = 10;

    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const uint InitialBufferSize = 512 * 1024;
    private const uint MaxBufferSize = 64 * 1024 * 1024;
    private const int MaxGrowAttempts = 8;

    private readonly ISystemMetricsApi _api;
    private readonly int _logicalProcessors;
    private readonly ProcessKeyMap _map = new(MaxProcesses);
    private readonly long[] _lastCpu = new long[MaxProcesses];
    private readonly long[] _cpuDelta = new long[MaxProcesses];
    private readonly long[] _privateWorkingSet = new long[MaxProcesses];
    private readonly nint[] _namePtr = new nint[MaxProcesses];
    private readonly int[] _nameLength = new int[MaxProcesses];
    private readonly int[] _liveSlots = new int[MaxProcesses];
    private byte* _buffer;
    private uint _bufferSize;
    private long _lastTimestamp;
    private bool _primed;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessSampler"/> class.
    /// </summary>
    /// <param name="api">Native layer.</param>
    public ProcessSampler(ISystemMetricsApi api)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        var processors = api.GetActiveProcessorCount();
        _logicalProcessors = processors > 0 ? processors : Environment.ProcessorCount;
        _bufferSize = InitialBufferSize;
        _buffer = (byte*)NativeMemory.Alloc(_bufferSize);
    }

    /// <inheritdoc />
    public TimeSpan Period => TimeSpan.FromSeconds(2);

    /// <summary>Gets the top processes by CPU share (0..1 of the machine); empty until the second successful pass.</summary>
    public TopList TopCpu { get; } = new(TopCount);

    /// <summary>Gets the top processes by private working set (bytes).</summary>
    public TopList TopRam { get; } = new(TopCount);

    /// <summary>Gets a value indicating whether <see cref="TopCpu"/> holds a measured delta.</summary>
    public bool HasCpuValue { get; private set; }

    /// <summary>Gets a value indicating whether the machine-wide memory figures of the latest pass are valid.</summary>
    public bool HasMemory { get; private set; }

    /// <summary>Gets the installed physical memory in bytes (0 when <see cref="HasMemory"/> is false).</summary>
    public long MemoryTotalBytes { get; private set; }

    /// <summary>Gets the physical memory in use machine-wide in bytes (0 when <see cref="HasMemory"/> is false).</summary>
    public long MemoryUsedBytes { get; private set; }

    /// <summary>Gets the number of processes in the latest successful snapshot (0 after a failure).</summary>
    public int LiveCount { get; private set; }

    /// <summary>Gets the number of buffer growths since construction (diagnostics).</summary>
    public int BufferGrowths { get; private set; }

    /// <summary>Gets the number of failed passes since construction (diagnostics).</summary>
    public long Failures { get; private set; }

    /// <summary>Gets the number of processes that did not fit into the key table since construction (diagnostics).</summary>
    public long Overflow => _map.Overflow;

    /// <summary>Gets the current buffer size in bytes (diagnostics/tests).</summary>
    public uint BufferSize => _bufferSize;

    /// <inheritdoc />
    public void Sample(long timestamp)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        SampleMemory();
        if (!Query(out var validLength))
        {
            Failures++;
            ClearPublished();
            return;
        }

        var wall100Ns = _primed ? (timestamp - _lastTimestamp) * 1e7 / Stopwatch.Frequency : 0;
        _lastTimestamp = timestamp;

        _map.BeginPass();
        LiveCount = 0;
        if (!Walk(validLength))
        {
            // Malformed chain: nothing from this snapshot is trusted.
            _map.EndPass();
            Failures++;
            ClearPublished();
            return;
        }

        _map.EndPass();
        SelectTop(wall100Ns);
        HasCpuValue = _primed && wall100Ns > 0;
        _primed = true;
    }

    /// <summary>
    /// Copies the image name of the process with <paramref name="pid"/> from the latest snapshot into
    /// <paramref name="list"/> at <paramref name="index"/> (empty when the PID is not in the snapshot).
    /// Linear search; meant for ≤ 10 lookups per pass.
    /// </summary>
    /// <param name="pid">Process identifier.</param>
    /// <param name="list">Target list.</param>
    /// <param name="index">Entry index in <paramref name="list"/>.</param>
    public void CopyNameByPid(long pid, TopList list, int index)
    {
        ArgumentNullException.ThrowIfNull(list);
        for (var i = 0; i < LiveCount; i++)
        {
            var slot = _liveSlots[i];
            if (_map.PidOf(slot) == pid)
            {
                list.SetName(index, NameOf(slot));
                return;
            }
        }

        list.SetName(index, default);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        LiveCount = 0;
        NativeMemory.Free(_buffer);
        _buffer = null;
        _bufferSize = 0;
    }

    // On success the call reports the bytes written; fall back to the whole buffer if it reports nothing useful.
    private static uint ValidLength(uint reported, uint bufferSize)
        => reported > 0 && reported <= bufferSize ? reported : bufferSize;

    private ReadOnlySpan<char> NameOf(int slot) => new((void*)_namePtr[slot], _nameLength[slot]);

    // Machine-wide used physical memory (total - available, like Task Manager); independent of the process query.
    private void SampleMemory()
    {
        if (_api.GetPhysicalMemory(out var total, out var available) && total > 0 && total <= long.MaxValue)
        {
            HasMemory = true;
            MemoryTotalBytes = (long)total;
            MemoryUsedBytes = (long)(total - Math.Min(available, total));
        }
        else
        {
            HasMemory = false;
            MemoryTotalBytes = 0;
            MemoryUsedBytes = 0;
        }
    }

    private void ClearPublished()
    {
        LiveCount = 0;
        HasCpuValue = false;
        TopCpu.Clear();
        TopRam.Clear();
    }

    private bool Walk(uint validLength)
    {
        var start = (nint)_buffer;
        var end = start + (nint)validLength;
        uint offset = 0;
        while (true)
        {
            if ((ulong)offset + (ulong)sizeof(SystemProcessInformation) > validLength)
            {
                return false;
            }

            var p = (SystemProcessInformation*)(_buffer + offset);
            var slot = _map.GetOrAdd((long)p->UniqueProcessId, p->CreateTime, out var added);
            if (slot >= 0)
            {
                var cpu = p->KernelTime + p->UserTime;
                _cpuDelta[slot] = added ? 0 : Math.Max(0, cpu - _lastCpu[slot]);
                _lastCpu[slot] = cpu;
                _privateWorkingSet[slot] = p->WorkingSetPrivateSize;

                // Names must point into this snapshot; anything else is treated as "no name".
                var name = p->ImageName.Buffer;
                var nameBytes = p->ImageName.Length;
                var nameOk = name != 0 && name >= start && name + nameBytes <= end;
                _namePtr[slot] = nameOk ? name : 0;
                _nameLength[slot] = nameOk ? nameBytes / 2 : 0;
                _liveSlots[LiveCount++] = slot;
            }

            if (p->NextEntryOffset == 0)
            {
                return true;
            }

            var next = (ulong)offset + p->NextEntryOffset;
            if (next >= validLength)
            {
                return false;
            }

            offset = (uint)next;
        }
    }

    private void SelectTop(double wall100Ns)
    {
        TopCpu.Clear();
        TopRam.Clear();
        var cpuScale = wall100Ns > 0 ? 1.0 / (wall100Ns * _logicalProcessors) : 0;
        var withCpu = _primed && cpuScale > 0;
        for (var i = 0; i < LiveCount; i++)
        {
            var slot = _liveSlots[i];
            var pid = _map.PidOf(slot);
            if (pid == 0)
            {
                continue; // System Idle Process
            }

            if (withCpu)
            {
                TopCpu.Offer(Math.Min(1.0, _cpuDelta[slot] * cpuScale), slot, pid);
            }

            TopRam.Offer(_privateWorkingSet[slot], slot, pid);
        }

        CopyNames(TopCpu);
        CopyNames(TopRam);
    }

    private void CopyNames(TopList list)
    {
        for (var i = 0; i < list.Count; i++)
        {
            list.SetName(i, NameOf(list.TagAt(i)));
        }
    }

    private bool Query(out uint validLength)
    {
        validLength = 0;
        var status = _api.QueryProcessInformation(new Span<byte>(_buffer, (int)_bufferSize), out var needed);
        if (status == 0)
        {
            validLength = ValidLength(needed, _bufferSize);
            return true;
        }

        // Grow ×2 (at least to the reported size; the list can grow between two calls). The current buffer is
        // replaced only once a query into the new one succeeded, so a failure leaves a consistent state.
        var newSize = _bufferSize;
        for (var attempt = 0; attempt < MaxGrowAttempts && status == StatusInfoLengthMismatch; attempt++)
        {
            do
            {
                newSize = newSize >= MaxBufferSize / 2 ? MaxBufferSize : newSize * 2;
            }
            while (newSize < needed && newSize < MaxBufferSize);

            var candidate = (byte*)NativeMemory.Alloc(newSize);
            status = _api.QueryProcessInformation(new Span<byte>(candidate, (int)newSize), out needed);
            if (status == 0)
            {
                NativeMemory.Free(_buffer);
                _buffer = candidate;
                _bufferSize = newSize;
                BufferGrowths++;
                validLength = ValidLength(needed, newSize);
                return true;
            }

            NativeMemory.Free(candidate);
        }

        return false;
    }
}
