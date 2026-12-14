using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DesktopOrganizer.Services.Interfaces;
using DesktopOrganizer.Services.Models.SystemMetrics;

namespace DesktopOrganizer.Tests.Fakes;

/// <summary>
/// Hand-written <see cref="ISystemMetricsApi"/> (the interface has <see cref="Span{T}"/> parameters, which Moq cannot
/// proxy). Serves configurable cores, processes, interfaces and drives, counts every call per member (thread-safe,
/// the service calls it from its own thread) and — together with the data it serves — allocates nothing per call,
/// so the samplers' allocation tests measure the samplers, not the fake. PDH, ICMP and adapter calls fail, which
/// leaves the GPU, ping and LAN samplers in their documented "no value" state.
/// </summary>
internal sealed unsafe class FakeSystemMetricsApi : ISystemMetricsApi
{
    /// <summary><c>STATUS_INFO_LENGTH_MISMATCH</c>.</summary>
    public const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    private readonly object _gate = new();
    private readonly List<string> _log = [];
    private int _activeProcessorCountCalls;
    private int _processorPerformanceCalls;
    private int _processInformationCalls;
    private int _pdhOpenCalls;
    private int _interfaceTableCalls;
    private int _interfaceEntryCalls;
    private int _logicalDrivesCalls;
    private int _diskFreeSpaceCalls;
    private int _adapterCalls;
    private int _physicalMemoryCalls;
    private int _icmpCreateCalls;
    private int _throwFromProcessorPerformance;

    /// <summary>Gets or sets the value <see cref="GetActiveProcessorCount"/> returns.</summary>
    public int ProcessorCount { get; set; } = 4;

    /// <summary>Gets or sets the per-processor times served by <see cref="QueryProcessorPerformance"/>.</summary>
    public ProcessorPerformanceInformation[] Cores { get; set; } = [];

    /// <summary>Gets or sets the status <see cref="QueryProcessorPerformance"/> returns.</summary>
    public int CoreStatus { get; set; }

    /// <summary>Gets or sets the idle time every core gains per query (0 = static values).</summary>
    public long AutoIdleStep { get; set; }

    /// <summary>Gets or sets the kernel time (idle included) every core gains per query.</summary>
    public long AutoKernelStep { get; set; }

    /// <summary>Gets or sets the processes served by <see cref="QueryProcessInformation"/>.</summary>
    public FakeSystemMetricsProcess[] Processes { get; set; } = [];

    /// <summary>Gets or sets the status <see cref="QueryProcessInformation"/> returns when it is not a length mismatch.</summary>
    public int ProcessStatus { get; set; }

    /// <summary>Gets or sets extra bytes the process snapshot claims to need (forces the sampler to grow its buffer).</summary>
    public int ProcessPaddingBytes { get; set; }

    /// <summary>Gets or sets the interface rows served by the interface table and entry queries.</summary>
    public NetworkInterfaceRow[] Interfaces { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether <see cref="GetInterfaceEntry"/> fails.</summary>
    public bool FailInterfaceEntries { get; set; }

    /// <summary>Gets or sets the octets every interface gains per entry query, in and out (0 = static values).</summary>
    public ulong AutoOctetStep { get; set; }

    /// <summary>Gets or sets the logical drives.</summary>
    public FakeSystemMetricsDrive[] Drives { get; set; } = [];

    /// <summary>Gets or sets the total physical memory <see cref="GetPhysicalMemory"/> reports.</summary>
    public ulong MemoryTotalBytes { get; set; } = 16UL * 1024 * 1024 * 1024;

    /// <summary>Gets or sets the available physical memory <see cref="GetPhysicalMemory"/> reports.</summary>
    public ulong MemoryAvailableBytes { get; set; } = 4UL * 1024 * 1024 * 1024;

    /// <summary>Gets or sets a value indicating whether <see cref="GetPhysicalMemory"/> fails.</summary>
    public bool FailPhysicalMemory { get; set; }

    /// <summary>Gets a value indicating whether member calls are recorded in <see cref="CallLog"/> (allocates; off by default).</summary>
    public bool RecordCalls { get; set; }

    /// <summary>Gets the number of <see cref="GetActiveProcessorCount"/> calls.</summary>
    public int ActiveProcessorCountCalls => Volatile.Read(ref _activeProcessorCountCalls);

    /// <summary>Gets the number of <see cref="QueryProcessorPerformance"/> calls.</summary>
    public int ProcessorPerformanceCalls => Volatile.Read(ref _processorPerformanceCalls);

    /// <summary>Gets the number of <see cref="QueryProcessInformation"/> calls.</summary>
    public int ProcessInformationCalls => Volatile.Read(ref _processInformationCalls);

    /// <summary>Gets the number of <see cref="PdhOpenQuery"/> calls.</summary>
    public int PdhOpenCalls => Volatile.Read(ref _pdhOpenCalls);

    /// <summary>Gets the number of <see cref="GetInterfaceTable"/> calls.</summary>
    public int InterfaceTableCalls => Volatile.Read(ref _interfaceTableCalls);

    /// <summary>Gets the number of <see cref="GetInterfaceEntry"/> calls.</summary>
    public int InterfaceEntryCalls => Volatile.Read(ref _interfaceEntryCalls);

    /// <summary>Gets the number of <see cref="GetLogicalDrives"/> calls.</summary>
    public int LogicalDrivesCalls => Volatile.Read(ref _logicalDrivesCalls);

    /// <summary>Gets the number of <see cref="GetDiskFreeSpace"/> calls.</summary>
    public int DiskFreeSpaceCalls => Volatile.Read(ref _diskFreeSpaceCalls);

    /// <summary>Gets the number of <see cref="GetPhysicalMemory"/> calls.</summary>
    public int PhysicalMemoryCalls => Volatile.Read(ref _physicalMemoryCalls);

    /// <summary>Gets the number of <see cref="GetAdaptersAddresses"/> calls.</summary>
    public int AdapterCalls => Volatile.Read(ref _adapterCalls);

    /// <summary>Gets the number of <see cref="IcmpCreateFile"/> calls (one per created ping sampler).</summary>
    public int IcmpCreateCalls => Volatile.Read(ref _icmpCreateCalls);

    /// <summary>Gets the number of calls of every member together.</summary>
    public int TotalCalls =>
        ActiveProcessorCountCalls + ProcessorPerformanceCalls + ProcessInformationCalls + PdhOpenCalls
        + InterfaceTableCalls + InterfaceEntryCalls + LogicalDrivesCalls + DiskFreeSpaceCalls + PhysicalMemoryCalls + AdapterCalls + IcmpCreateCalls;

    /// <summary>Gets a copy of the recorded member names in call order (needs <see cref="RecordCalls"/>).</summary>
    public string[] CallLog
    {
        get
        {
            lock (_gate)
            {
                return [.. _log];
            }
        }
    }

    /// <summary>Makes the next <paramref name="count"/> <see cref="QueryProcessorPerformance"/> calls throw.</summary>
    /// <param name="count">Number of calls that throw.</param>
    public void ThrowFromProcessorPerformance(int count) => Volatile.Write(ref _throwFromProcessorPerformance, count);

    /// <summary>Builds <paramref name="count"/> cores with static times.</summary>
    /// <param name="count">Number of cores.</param>
    public void SetCoreCount(int count) => Cores = new ProcessorPerformanceInformation[count];

    /// <inheritdoc />
    public int GetActiveProcessorCount()
    {
        Record(nameof(GetActiveProcessorCount));
        Interlocked.Increment(ref _activeProcessorCountCalls);
        return ProcessorCount;
    }

    /// <inheritdoc />
    public int QueryProcessorPerformance(Span<ProcessorPerformanceInformation> buffer, out int count)
    {
        Record(nameof(QueryProcessorPerformance));
        Interlocked.Increment(ref _processorPerformanceCalls);
        if (Volatile.Read(ref _throwFromProcessorPerformance) > 0)
        {
            Interlocked.Decrement(ref _throwFromProcessorPerformance);
            throw new InvalidOperationException("fake processor performance failure");
        }

        lock (_gate)
        {
            count = 0;
            if (CoreStatus != 0)
            {
                return CoreStatus;
            }

            var n = Math.Min(buffer.Length, Cores.Length);
            for (var i = 0; i < n; i++)
            {
                if (AutoKernelStep != 0 || AutoIdleStep != 0)
                {
                    Cores[i].IdleTime += AutoIdleStep;
                    Cores[i].KernelTime += AutoKernelStep;
                }

                buffer[i] = Cores[i];
            }

            count = n;
            return 0;
        }
    }

    /// <inheritdoc />
    public int QueryProcessInformation(Span<byte> buffer, out uint requiredLength)
    {
        Record(nameof(QueryProcessInformation));
        Interlocked.Increment(ref _processInformationCalls);
        lock (_gate)
        {
            requiredLength = 0;
            if (ProcessStatus != 0)
            {
                return ProcessStatus;
            }

            var recordSize = Unsafe.SizeOf<SystemProcessInformation>();
            long total = 0;
            foreach (var p in Processes)
            {
                total += RecordLength(recordSize, p);
            }

            total += ProcessPaddingBytes;
            requiredLength = (uint)total;
            if (total > buffer.Length)
            {
                return StatusInfoLengthMismatch;
            }

            var baseAddress = (nint)Unsafe.AsPointer(ref MemoryMarshal.GetReference(buffer));
            var offset = 0;
            for (var i = 0; i < Processes.Length; i++)
            {
                var p = Processes[i];
                var length = RecordLength(recordSize, p);
                var nameBytes = p.Name.Length * 2;
                var record = default(SystemProcessInformation);
                record.NextEntryOffset = i == Processes.Length - 1 ? 0u : (uint)length;
                record.UniqueProcessId = (nint)p.Pid;
                record.CreateTime = p.CreateTime;
                record.KernelTime = p.KernelTime;
                record.UserTime = p.UserTime;
                record.WorkingSetPrivateSize = p.PrivateBytes;
                record.ImageName = new NativeUnicodeString
                {
                    Length = (ushort)nameBytes,
                    MaximumLength = (ushort)nameBytes,
                    Buffer = nameBytes == 0 ? 0 : baseAddress + offset + recordSize,
                };
                Unsafe.WriteUnaligned(ref buffer[offset], record);
                p.Name.AsSpan().CopyTo(MemoryMarshal.Cast<byte, char>(buffer.Slice(offset + recordSize, nameBytes)));
                offset += length;
            }

            return 0;
        }
    }

    /// <inheritdoc />
    public int PdhOpenQuery(out nint query)
    {
        Record(nameof(PdhOpenQuery));
        Interlocked.Increment(ref _pdhOpenCalls);
        query = 0;
        return unchecked((int)0xC0000BB8); // PDH_CSTATUS_NO_MACHINE-like failure: the GPU sampler stays closed
    }

    /// <inheritdoc />
    public int PdhAddEnglishCounter(nint query, string counterPath, out nint counter)
    {
        counter = 0;
        return -1;
    }

    /// <inheritdoc />
    public int PdhCollectQueryData(nint query) => -1;

    /// <inheritdoc />
    public int PdhGetFormattedCounterArrayDouble(nint counter, Span<byte> buffer, out uint requiredSize, out uint itemCount)
    {
        requiredSize = 0;
        itemCount = 0;
        return -1;
    }

    /// <inheritdoc />
    public int PdhCloseQuery(nint query) => 0;

    /// <inheritdoc />
    public int GetInterfaceTable(Span<NetworkInterfaceRow> rows, out int count)
    {
        Record(nameof(GetInterfaceTable));
        Interlocked.Increment(ref _interfaceTableCalls);
        lock (_gate)
        {
            count = Math.Min(rows.Length, Interfaces.Length);
            Interfaces.AsSpan(0, count).CopyTo(rows);
            return 0;
        }
    }

    /// <inheritdoc />
    public int GetInterfaceEntry(ulong interfaceLuid, out NetworkInterfaceRow row)
    {
        Record(nameof(GetInterfaceEntry));
        Interlocked.Increment(ref _interfaceEntryCalls);
        lock (_gate)
        {
            row = default;
            if (FailInterfaceEntries)
            {
                return 1;
            }

            for (var i = 0; i < Interfaces.Length; i++)
            {
                if (Interfaces[i].InterfaceLuid != interfaceLuid)
                {
                    continue;
                }

                Interfaces[i].InOctets += AutoOctetStep;
                Interfaces[i].OutOctets += AutoOctetStep;
                row = Interfaces[i];
                return 0;
            }

            return 1;
        }
    }

    /// <inheritdoc />
    public uint GetLogicalDrives()
    {
        Record(nameof(GetLogicalDrives));
        Interlocked.Increment(ref _logicalDrivesCalls);
        lock (_gate)
        {
            uint mask = 0;
            foreach (var d in Drives)
            {
                mask |= 1u << (d.Letter - 'A');
            }

            return mask;
        }
    }

    /// <inheritdoc />
    public uint GetDriveType(string rootPath)
    {
        lock (_gate)
        {
            foreach (var d in Drives)
            {
                if (d.Letter == rootPath[0])
                {
                    return d.DriveType;
                }
            }

            return 1; // DRIVE_NO_ROOT_DIR
        }
    }

    /// <inheritdoc />
    public bool GetDiskFreeSpace(string rootPath, out ulong freeBytesAvailableToCaller, out ulong totalBytes)
    {
        Record(nameof(GetDiskFreeSpace));
        Interlocked.Increment(ref _diskFreeSpaceCalls);
        lock (_gate)
        {
            freeBytesAvailableToCaller = 0;
            totalBytes = 0;
            foreach (var d in Drives)
            {
                if (d.Letter == rootPath[0] && d.QuerySucceeds)
                {
                    freeBytesAvailableToCaller = d.FreeBytes;
                    totalBytes = d.TotalBytes;
                    return true;
                }
            }

            return false;
        }
    }

    /// <inheritdoc />
    public bool GetPhysicalMemory(out ulong totalBytes, out ulong availableBytes)
    {
        Record(nameof(GetPhysicalMemory));
        Interlocked.Increment(ref _physicalMemoryCalls);
        totalBytes = FailPhysicalMemory ? 0 : MemoryTotalBytes;
        availableBytes = FailPhysicalMemory ? 0 : MemoryAvailableBytes;
        return !FailPhysicalMemory;
    }

    /// <inheritdoc />
    public uint GetAdaptersAddresses(uint family, uint flags, Span<byte> buffer, out uint requiredSize)
    {
        Record(nameof(GetAdaptersAddresses));
        Interlocked.Increment(ref _adapterCalls);
        requiredSize = 0;
        return 232; // ERROR_NO_DATA
    }

    /// <inheritdoc />
    public nint IcmpCreateFile()
    {
        Record(nameof(IcmpCreateFile));
        Interlocked.Increment(ref _icmpCreateCalls);
        return -1; // INVALID_HANDLE_VALUE: the ping sampler stays inactive and never touches DNS
    }

    /// <inheritdoc />
    public bool IcmpCloseHandle(nint icmpHandle) => true;

    /// <inheritdoc />
    public uint IcmpSendEcho2(
        nint icmpHandle,
        EventWaitHandle completion,
        uint destination,
        nint requestData,
        ushort requestSize,
        nint replyBuffer,
        uint replySize,
        uint timeoutMs,
        out int lastError)
    {
        lastError = 1;
        return 0;
    }

    /// <inheritdoc />
    public uint IcmpParseReplies(nint replyBuffer, uint replySize) => 0;

    private static int RecordLength(int recordSize, FakeSystemMetricsProcess process)
        => (recordSize + (process.Name.Length * 2) + 7) & ~7;

    private void Record(string member)
    {
        if (!RecordCalls)
        {
            return;
        }

        lock (_gate)
        {
            _log.Add(member);
        }
    }
}
