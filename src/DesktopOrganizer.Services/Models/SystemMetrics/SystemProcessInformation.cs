namespace DesktopOrganizer.Services.Models.SystemMetrics;

/// <summary>
/// Prefix of <c>SYSTEM_PROCESS_INFORMATION</c> (<c>NtQuerySystemInformation</c> class 5). Only fields that are
/// stable since Windows 8 are read; the IO counters and the thread array that follow are not mapped.
/// Entries are chained by <see cref="NextEntryOffset"/> (0 = last entry). Pointer-sized fields are
/// <see cref="nint"/>/<see cref="nuint"/>, so the sequential layout matches both 32- and 64-bit processes
/// (64-bit: <see cref="UniqueProcessId"/> at 80, <see cref="WorkingSetSize"/> at 144).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SystemProcessInformation
{
    /// <summary>Byte offset of the next entry from the start of this one; 0 for the last entry.</summary>
    public uint NextEntryOffset;

    /// <summary>Number of threads.</summary>
    public uint NumberOfThreads;

    /// <summary>Private working set in bytes (Task Manager's "Memory" column).</summary>
    public long WorkingSetPrivateSize;

    /// <summary>Hard fault count.</summary>
    public uint HardFaultCount;

    /// <summary>Thread count high watermark.</summary>
    public uint NumberOfThreadsHighWatermark;

    /// <summary>Cycle time.</summary>
    public ulong CycleTime;

    /// <summary>Process creation time (FILETIME, 100 ns); with the PID it identifies a process instance.</summary>
    public long CreateTime;

    /// <summary>Cumulative user time in 100 ns units.</summary>
    public long UserTime;

    /// <summary>Cumulative kernel time in 100 ns units.</summary>
    public long KernelTime;

    /// <summary>Image name (for example <c>explorer.exe</c>); empty for the idle process.</summary>
    public NativeUnicodeString ImageName;

    /// <summary>Base priority.</summary>
    public int BasePriority;

    /// <summary>Process identifier.</summary>
    public nint UniqueProcessId;

    /// <summary>Parent process identifier.</summary>
    public nint InheritedFromUniqueProcessId;

    /// <summary>Handle count.</summary>
    public uint HandleCount;

    /// <summary>Session identifier.</summary>
    public uint SessionId;

    /// <summary>Process key.</summary>
    public nuint UniqueProcessKey;

    /// <summary>Peak virtual size.</summary>
    public nuint PeakVirtualSize;

    /// <summary>Virtual size.</summary>
    public nuint VirtualSize;

    /// <summary>Page fault count.</summary>
    public uint PageFaultCount;

    /// <summary>Peak working set in bytes.</summary>
    public nuint PeakWorkingSetSize;

    /// <summary>Working set in bytes.</summary>
    public nuint WorkingSetSize;

    /// <summary>Peak paged pool quota.</summary>
    public nuint QuotaPeakPagedPoolUsage;

    /// <summary>Paged pool quota.</summary>
    public nuint QuotaPagedPoolUsage;

    /// <summary>Peak non-paged pool quota.</summary>
    public nuint QuotaPeakNonPagedPoolUsage;

    /// <summary>Non-paged pool quota.</summary>
    public nuint QuotaNonPagedPoolUsage;

    /// <summary>Commit charge (private bytes).</summary>
    public nuint PagefileUsage;

    /// <summary>Peak commit charge.</summary>
    public nuint PeakPagefileUsage;

    /// <summary>Private page count.</summary>
    public nuint PrivatePageCount;
}
