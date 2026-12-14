using System.Runtime.InteropServices;

namespace SysmonProbe;

/// <summary>
/// Every P/Invoke used by the probe. The product keeps P/Invoke behind INativeApi (Stage 1: ISystemMetricsApi);
/// this standalone diagnostic tool declares them here. All signatures are blittable (<c>LibraryImport</c>,
/// pointers, no string marshalling in the sampling loop: UTF-16 <c>string</c> in-parameters are pinned, not copied).
/// Struct layouts are the 64-bit ones; <see cref="Program"/> refuses to run in a 32-bit process and checks
/// the offsets the samplers depend on before measuring anything.
/// </summary>
internal static unsafe partial class NativeMethods
{
    public const int StatusSuccess = 0;
    public const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    public const int SystemProcessInformationClass = 5;
    public const int SystemProcessorPerformanceInformationClass = 8;

    public const uint ProcessQueryLimitedInformation = 0x1000;

    public const uint CreateWaitableTimerHighResolution = 0x00000002;
    public const uint TimerAllAccess = 0x001F0003;
    public const uint Infinite = 0xFFFFFFFF;

    public const uint DriveFixed = 3;

    public const int ErrorIoPending = 997;
    public const int ErrorBufferOverflow = 111;
    public const int ErrorSuccess = 0;

    public const uint AfInet = 2;
    public const uint GaaFlagSkipAnycast = 0x0002;
    public const uint GaaFlagSkipMulticast = 0x0004;
    public const uint GaaFlagSkipDnsServer = 0x0008;
    public const uint GaaFlagSkipFriendlyName = 0x0020;
    public const uint GaaFlagIncludeGateways = 0x0080;

    public const uint IfTypeSoftwareLoopback = 24;
    public const uint IfOperStatusUp = 1;

    public const uint PdhFmtDouble = 0x00000200;
    public const uint PdhFmtNoCap100 = 0x00008000;
    public const int PdhMoreData = unchecked((int)0x800007D2);
    public const uint PdhCstatusValidData = 0;
    public const uint PdhCstatusNewData = 1;

    public const uint D3dkmtQueryStatisticsAdapter = 0;
    public const uint D3dkmtQueryStatisticsProcessNode = 6;

    /// <summary>sizeof(D3DKMT_QUERYSTATISTICS) on 64-bit Windows (d3dkmthk.h; System Informer asserts 0x328).</summary>
    public const int D3dkmtQueryStatisticsSize = 0x328;

    /// <summary>Offset of the hProcess field (after Type and the 4-aligned LUID, padded to 8).</summary>
    public const int D3dkmtQsProcessOffset = 16;

    /// <summary>Offset of the QueryResult union.</summary>
    public const int D3dkmtQsResultOffset = 24;

    /// <summary>Offset of the trailing query union (NodeId for PROCESS_NODE): last 8-aligned ULONG of the struct.</summary>
    public const int D3dkmtQsQueryOffset = D3dkmtQueryStatisticsSize - 8;

    public static readonly nint CurrentProcess = -1;
    public static readonly nint CurrentThread = -2;

    // ---------------------------------------------------------------- structs

    [StructLayout(LayoutKind.Sequential)]
    public struct SystemProcessorPerformanceInformation
    {
        public long IdleTime;
        public long KernelTime;
        public long UserTime;
        public long DpcTime;
        public long InterruptTime;
        public uint InterruptCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public nint Buffer;
    }

    /// <summary>
    /// SYSTEM_PROCESS_INFORMATION prefix (fields stable since Windows 8; IO counters and the thread array that
    /// follow are not read). Natural 64-bit layout: UniqueProcessId at 80, WorkingSetSize at 144.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SystemProcessInformation
    {
        public uint NextEntryOffset;
        public uint NumberOfThreads;
        public long WorkingSetPrivateSize;
        public uint HardFaultCount;
        public uint NumberOfThreadsHighWatermark;
        public ulong CycleTime;
        public long CreateTime;
        public long UserTime;
        public long KernelTime;
        public UnicodeString ImageName;
        public int BasePriority;
        public nint UniqueProcessId;
        public nint InheritedFromUniqueProcessId;
        public uint HandleCount;
        public uint SessionId;
        public nuint UniqueProcessKey;
        public nuint PeakVirtualSize;
        public nuint VirtualSize;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivatePageCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessMemoryCountersEx
    {
        public uint Cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
    }

    /// <summary>MIB_IF_ROW2 (netioapi.h), 1352 bytes on 64-bit; only the fields the probe reads are mapped.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 1352)]
    public struct MibIfRow2
    {
        [FieldOffset(0)]
        public ulong InterfaceLuid;

        [FieldOffset(8)]
        public uint InterfaceIndex;

        [FieldOffset(1128)]
        public uint Type;

        [FieldOffset(1152)]
        public byte InterfaceAndOperStatusFlags;

        [FieldOffset(1156)]
        public uint OperStatus;

        [FieldOffset(1164)]
        public uint MediaConnectState;

        [FieldOffset(1208)]
        public ulong InOctets;

        [FieldOffset(1280)]
        public ulong OutOctets;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3dkmtAdapterInfo
    {
        public uint HAdapter;
        public uint LuidLow;
        public int LuidHigh;
        public uint NumOfSources;
        public int PrecisePresentRegionsPreferred;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3dkmtEnumAdapters2
    {
        public uint NumAdapters;
        public D3dkmtAdapterInfo* Adapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3dkmtCloseAdapter
    {
        public uint HAdapter;
    }

    /// <summary>PDH_FMT_COUNTERVALUE_ITEM_W with a PDH_FMT_DOUBLE value (24 bytes on 64-bit).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PdhFmtCounterValueItemDouble
    {
        public char* Name;
        public uint CStatus;
        public double DoubleValue;
    }

    /// <summary>ICMP_ECHO_REPLY prefix (Address, Status, RoundTripTime).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct IcmpEchoReply
    {
        public uint Address;
        public uint Status;
        public uint RoundTripTime;
        public ushort DataSize;
        public ushort Reserved;
        public nint Data;
    }

    // ---------------------------------------------------------------- ntdll

    [LibraryImport("ntdll.dll")]
    public static partial int NtQuerySystemInformation(int systemInformationClass, void* systemInformation, uint systemInformationLength, uint* returnLength);

    // ---------------------------------------------------------------- kernel32

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetProcessTimes(nint process, long* creationTime, long* exitTime, long* kernelTime, long* userTime);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetThreadTimes(nint thread, long* creationTime, long* exitTime, long* kernelTime, long* userTime);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool K32GetProcessMemoryInfo(nint process, ProcessMemoryCountersEx* counters, uint cb);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint CreateWaitableTimerExW(nint timerAttributes, char* timerName, uint flags, uint desiredAccess);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWaitableTimer(nint timer, long* dueTime, int period, nint completionRoutine, nint argToCompletionRoutine, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    public static partial uint GetLogicalDrives();

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint GetDriveTypeW(string rootPathName);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetDiskFreeSpaceExW(string directoryName, ulong* freeBytesAvailableToCaller, ulong* totalNumberOfBytes, ulong* totalNumberOfFreeBytes);

    // ---------------------------------------------------------------- iphlpapi

    [LibraryImport("iphlpapi.dll")]
    public static partial int GetIfTable2(void** table);

    [LibraryImport("iphlpapi.dll")]
    public static partial void FreeMibTable(void* memory);

    [LibraryImport("iphlpapi.dll")]
    public static partial int GetIfEntry2(MibIfRow2* row);

    [LibraryImport("iphlpapi.dll")]
    public static partial uint GetAdaptersAddresses(uint family, uint flags, nint reserved, byte* adapterAddresses, uint* sizePointer);

    [LibraryImport("iphlpapi.dll", SetLastError = true)]
    public static partial nint IcmpCreateFile();

    [LibraryImport("iphlpapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IcmpCloseHandle(nint icmpHandle);

    [LibraryImport("iphlpapi.dll", SetLastError = true)]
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

    [LibraryImport("iphlpapi.dll", SetLastError = true)]
    public static partial uint IcmpParseReplies(void* replyBuffer, uint replySize);

    // ---------------------------------------------------------------- gdi32 (D3DKMT)

    [LibraryImport("gdi32.dll")]
    public static partial int D3DKMTEnumAdapters2(D3dkmtEnumAdapters2* enumAdapters);

    [LibraryImport("gdi32.dll")]
    public static partial int D3DKMTCloseAdapter(D3dkmtCloseAdapter* closeAdapter);

    [LibraryImport("gdi32.dll")]
    public static partial int D3DKMTQueryStatistics(void* queryStatistics);

    // ---------------------------------------------------------------- pdh

    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int PdhOpenQueryW(string? dataSource, nint userData, nint* query);

    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int PdhAddEnglishCounterW(nint query, string fullCounterPath, nint userData, nint* counter);

    [LibraryImport("pdh.dll")]
    public static partial int PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll")]
    public static partial int PdhGetFormattedCounterArrayW(nint counter, uint format, uint* bufferSize, uint* itemCount, void* itemBuffer);

    [LibraryImport("pdh.dll")]
    public static partial int PdhCloseQuery(nint query);
}
