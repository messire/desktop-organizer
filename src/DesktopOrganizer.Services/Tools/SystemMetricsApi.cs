using DesktopOrganizer.Services.Models.SystemMetrics;

namespace DesktopOrganizer.Services.Tools;

/// <inheritdoc />
/// <remarks>
/// Stateless: every member is a thin, allocation-free wrapper over one native call (or a call pair that must not
/// be split, such as <c>GetIfTable2</c>/<c>FreeMibTable</c>). Ported from <c>tools/sysmon-probe</c> (Stage 0);
/// the D3DKMT GPU path is intentionally absent (G0: it failed on every query on Windows 11 build 26300).
/// MANUAL VERIFY (Win10/Win11): see docs/PLANS/system-monitor-plan.md §1.6.
/// </remarks>
internal sealed unsafe partial class SystemMetricsApi : ISystemMetricsApi
{
    /// <inheritdoc />
    public int GetActiveProcessorCount()
        => (int)NativeMethods.GetActiveProcessorCount(NativeMethods.AllProcessorGroups);

    /// <inheritdoc />
    public int QueryProcessorPerformance(Span<ProcessorPerformanceInformation> buffer, out int count)
    {
        count = 0;
        var bytes = (uint)(buffer.Length * sizeof(ProcessorPerformanceInformation));
        uint returned = 0;
        int status;
        fixed (ProcessorPerformanceInformation* p = buffer)
        {
            status = NativeMethods.NtQuerySystemInformation(NativeMethods.SystemProcessorPerformanceInformationClass, p, bytes, &returned);
        }

        if (status == 0)
        {
            count = Math.Min(buffer.Length, (int)(returned / (uint)sizeof(ProcessorPerformanceInformation)));
        }

        return status;
    }

    /// <inheritdoc />
    public int QueryProcessInformation(Span<byte> buffer, out uint requiredLength)
    {
        uint needed = 0;
        int status;
        fixed (byte* p = buffer)
        {
            status = NativeMethods.NtQuerySystemInformation(NativeMethods.SystemProcessInformationClass, p, (uint)buffer.Length, &needed);
        }

        requiredLength = needed;
        return status;
    }

    /// <inheritdoc />
    public int PdhOpenQuery(out nint query)
    {
        nint q = 0;
        var status = NativeMethods.PdhOpenQueryW(null, 0, &q);
        query = q;
        return status;
    }

    /// <inheritdoc />
    public int PdhAddEnglishCounter(nint query, string counterPath, out nint counter)
    {
        nint c = 0;
        var status = NativeMethods.PdhAddEnglishCounterW(query, counterPath, 0, &c);
        counter = c;
        return status;
    }

    /// <inheritdoc />
    public int PdhCollectQueryData(nint query) => NativeMethods.PdhCollectQueryData(query);

    /// <inheritdoc />
    public int PdhGetFormattedCounterArrayDouble(nint counter, Span<byte> buffer, out uint requiredSize, out uint itemCount)
    {
        var size = (uint)buffer.Length;
        uint items = 0;
        int status;
        fixed (byte* p = buffer)
        {
            status = NativeMethods.PdhGetFormattedCounterArrayW(counter, NativeMethods.PdhFmtDouble | NativeMethods.PdhFmtNoCap100, &size, &items, p);
        }

        requiredSize = size;
        itemCount = items;
        return status;
    }

    /// <inheritdoc />
    public int PdhCloseQuery(nint query) => NativeMethods.PdhCloseQuery(query);

    /// <inheritdoc />
    public int GetInterfaceTable(Span<NetworkInterfaceRow> rows, out int count)
    {
        count = 0;
        void* table = null;
        var error = NativeMethods.GetIfTable2(&table);
        if (error != 0 || table == null)
        {
            return error != 0 ? error : NativeMethods.ErrorNotEnoughMemory;
        }

        try
        {
            // MIB_IF_TABLE2: ULONG NumEntries; MIB_IF_ROW2 Table[] (8-aligned because of NET_LUID).
            var entries = *(uint*)table;
            var first = (MibIfRow2*)((byte*)table + 8);
            var n = (int)Math.Min(entries, (uint)rows.Length);
            for (var i = 0; i < n; i++)
            {
                rows[i] = ToRow(first + i);
            }

            count = n;
            return 0;
        }
        finally
        {
            NativeMethods.FreeMibTable(table);
        }
    }

    /// <inheritdoc />
    public int GetInterfaceEntry(ulong interfaceLuid, out NetworkInterfaceRow row)
    {
        MibIfRow2 native = default;
        native.InterfaceLuid = interfaceLuid;
        var error = NativeMethods.GetIfEntry2(&native);
        row = error == 0 ? ToRow(&native) : default;
        return error;
    }

    /// <inheritdoc />
    public uint GetLogicalDrives() => NativeMethods.GetLogicalDrives();

    /// <inheritdoc />
    public uint GetDriveType(string rootPath) => NativeMethods.GetDriveTypeW(rootPath);

    /// <inheritdoc />
    public bool GetDiskFreeSpace(string rootPath, out ulong freeBytesAvailableToCaller, out ulong totalBytes)
    {
        ulong available = 0;
        ulong total = 0;
        ulong totalFree = 0;
        var ok = NativeMethods.GetDiskFreeSpaceExW(rootPath, &available, &total, &totalFree);
        freeBytesAvailableToCaller = ok ? available : 0;
        totalBytes = ok ? total : 0;
        return ok;
    }

    /// <inheritdoc />
    public bool GetPhysicalMemory(out ulong totalBytes, out ulong availableBytes)
    {
        MemoryStatusEx status = default;
        status.Length = (uint)sizeof(MemoryStatusEx);
        var ok = NativeMethods.GlobalMemoryStatusEx(&status);
        totalBytes = ok ? status.TotalPhys : 0;
        availableBytes = ok ? status.AvailPhys : 0;
        return ok;
    }

    /// <inheritdoc />
    public uint GetAdaptersAddresses(uint family, uint flags, Span<byte> buffer, out uint requiredSize)
    {
        var size = (uint)buffer.Length;
        uint result;
        fixed (byte* p = buffer)
        {
            result = NativeMethods.GetAdaptersAddresses(family, flags, 0, p, &size);
        }

        requiredSize = size;
        return result;
    }

    /// <inheritdoc />
    public nint IcmpCreateFile() => NativeMethods.IcmpCreateFile();

    /// <inheritdoc />
    public bool IcmpCloseHandle(nint icmpHandle) => NativeMethods.IcmpCloseHandle(icmpHandle);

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
        ArgumentNullException.ThrowIfNull(completion);

        // The caller (PingSampler) keeps the event alive until it has been signalled, so the raw handle
        // cannot be closed under an in-flight request.
        var eventHandle = completion.SafeWaitHandle.DangerousGetHandle();
        var result = NativeMethods.IcmpSendEcho2(
            icmpHandle,
            eventHandle,
            0,
            0,
            destination,
            (void*)requestData,
            requestSize,
            0,
            (void*)replyBuffer,
            replySize,
            timeoutMs);
        lastError = result == 0 ? Marshal.GetLastPInvokeError() : 0;
        return result;
    }

    /// <inheritdoc />
    public uint IcmpParseReplies(nint replyBuffer, uint replySize)
        => NativeMethods.IcmpParseReplies((void*)replyBuffer, replySize);

    private static NetworkInterfaceRow ToRow(MibIfRow2* native) => new()
    {
        InterfaceLuid = native->InterfaceLuid,
        Type = native->Type,
        OperStatus = native->OperStatus,
        Flags = native->InterfaceAndOperStatusFlags,
        InOctets = native->InOctets,
        OutOctets = native->OutOctets,
    };

    /// <summary>
    /// <c>MIB_IF_ROW2</c> (netioapi.h), 1352 bytes; no pointer fields, so the offsets are the same for both
    /// bitnesses. Only the fields copied into <see cref="NetworkInterfaceRow"/> are mapped.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 1352)]
    private struct MibIfRow2
    {
        [FieldOffset(0)]
        public ulong InterfaceLuid;

        [FieldOffset(1128)]
        public uint Type;

        [FieldOffset(1152)]
        public byte InterfaceAndOperStatusFlags;

        [FieldOffset(1156)]
        public uint OperStatus;

        [FieldOffset(1208)]
        public ulong InOctets;

        [FieldOffset(1280)]
        public ulong OutOctets;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    private static partial class NativeMethods
    {
        public const int SystemProcessInformationClass = 5;
        public const int SystemProcessorPerformanceInformationClass = 8;
        public const ushort AllProcessorGroups = 0xFFFF;
        public const int ErrorNotEnoughMemory = 8;
        public const uint PdhFmtDouble = 0x00000200;
        public const uint PdhFmtNoCap100 = 0x00008000;

        [LibraryImport("ntdll.dll", EntryPoint = "NtQuerySystemInformation")]
        public static partial int NtQuerySystemInformation(int systemInformationClass, void* systemInformation, uint systemInformationLength, uint* returnLength);

        [LibraryImport("Kernel32.dll", EntryPoint = "GetActiveProcessorCount")]
        public static partial uint GetActiveProcessorCount(ushort groupNumber);

        [LibraryImport("Kernel32.dll", EntryPoint = "GetLogicalDrives")]
        public static partial uint GetLogicalDrives();

        [LibraryImport("Kernel32.dll", EntryPoint = "GetDriveTypeW", StringMarshalling = StringMarshalling.Utf16)]
        public static partial uint GetDriveTypeW(string rootPathName);

        [LibraryImport("Kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool GetDiskFreeSpaceExW(string directoryName, ulong* freeBytesAvailableToCaller, ulong* totalNumberOfBytes, ulong* totalNumberOfFreeBytes);

        [LibraryImport("Kernel32.dll", EntryPoint = "GlobalMemoryStatusEx", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool GlobalMemoryStatusEx(MemoryStatusEx* buffer);

        [LibraryImport("Iphlpapi.dll", EntryPoint = "GetIfTable2")]
        public static partial int GetIfTable2(void** table);

        [LibraryImport("Iphlpapi.dll", EntryPoint = "FreeMibTable")]
        public static partial void FreeMibTable(void* memory);

        [LibraryImport("Iphlpapi.dll", EntryPoint = "GetIfEntry2")]
        public static partial int GetIfEntry2(MibIfRow2* row);

        [LibraryImport("Iphlpapi.dll", EntryPoint = "GetAdaptersAddresses")]
        public static partial uint GetAdaptersAddresses(uint family, uint flags, nint reserved, byte* adapterAddresses, uint* sizePointer);

        [LibraryImport("Iphlpapi.dll", EntryPoint = "IcmpCreateFile", SetLastError = true)]
        public static partial nint IcmpCreateFile();

        [LibraryImport("Iphlpapi.dll", EntryPoint = "IcmpCloseHandle", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool IcmpCloseHandle(nint icmpHandle);

        [LibraryImport("Iphlpapi.dll", EntryPoint = "IcmpSendEcho2", SetLastError = true)]
        public static partial uint IcmpSendEcho2(
            nint icmpHandle,
            nint eventHandle,
            nint apcRoutine,
            nint apcContext,
            uint destinationAddress,
            void* requestData,
            ushort requestSize,
            nint requestOptions,
            void* replyBuffer,
            uint replySize,
            uint timeout);

        [LibraryImport("Iphlpapi.dll", EntryPoint = "IcmpParseReplies", SetLastError = true)]
        public static partial uint IcmpParseReplies(void* replyBuffer, uint replySize);

        [LibraryImport("Pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
        public static partial int PdhOpenQueryW(string? dataSource, nint userData, nint* query);

        [LibraryImport("Pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
        public static partial int PdhAddEnglishCounterW(nint query, string fullCounterPath, nint userData, nint* counter);

        [LibraryImport("Pdh.dll", EntryPoint = "PdhCollectQueryData")]
        public static partial int PdhCollectQueryData(nint query);

        [LibraryImport("Pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
        public static partial int PdhGetFormattedCounterArrayW(nint counter, uint format, uint* bufferSize, uint* itemCount, void* itemBuffer);

        [LibraryImport("Pdh.dll", EntryPoint = "PdhCloseQuery")]
        public static partial int PdhCloseQuery(nint query);
    }
}
