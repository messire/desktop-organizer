using DesktopOrganizer.Services.Models.SystemMetrics;

namespace DesktopOrganizer.Services.Interfaces;

/// <summary>
/// The native surface of the system monitor samplers (docs/PLANS/system-monitor-plan.md §1.1, P1): every
/// P/Invoke they need, kept behind an interface next to <see cref="INativeApi"/> — the same invariant
/// (no P/Invoke outside <c>Tools/</c>), but a separate narrow interface so the samplers can run against a fake
/// and the <see cref="INativeApi"/> mocks of the rest of the test suite do not grow.
/// </summary>
/// <remarks>
/// <para>
/// The members stay close to the Win32/NT calls (status codes are returned, never thrown) because the samplers'
/// own logic — buffer growth on <c>STATUS_INFO_LENGTH_MISMATCH</c>/<c>PDH_MORE_DATA</c>, parsing of chained
/// native records — is what the tests exercise. None of the members allocates managed memory; string
/// parameters are pinned by the generated stubs, not copied.
/// </para>
/// <para>
/// Buffers whose content contains pointers into themselves (process records, PDH items, adapter lists) must be
/// unmanaged or pinned memory that stays at the same address while the caller parses it. Implementations are
/// stateless and thread-safe.
/// </para>
/// </remarks>
internal interface ISystemMetricsApi
{
    /// <summary>
    /// Returns the number of active logical processors across all processor groups
    /// (<c>GetActiveProcessorCount(ALL_PROCESSOR_GROUPS)</c>), or 0 on failure.
    /// </summary>
    int GetActiveProcessorCount();

    /// <summary>
    /// <c>NtQuerySystemInformation(SystemProcessorPerformanceInformation)</c>: per-processor cumulative times of
    /// the calling thread's processor group (at most 64 entries).
    /// </summary>
    /// <param name="buffer">Receives one entry per logical processor.</param>
    /// <param name="count">Number of entries written.</param>
    /// <returns>The <c>NTSTATUS</c>; 0 on success.</returns>
    int QueryProcessorPerformance(Span<ProcessorPerformanceInformation> buffer, out int count);

    /// <summary>
    /// <c>NtQuerySystemInformation(SystemProcessInformation)</c>: chained <see cref="SystemProcessInformation"/>
    /// records whose image names point into <paramref name="buffer"/>.
    /// </summary>
    /// <param name="buffer">Unmanaged (address-stable) buffer that receives the records.</param>
    /// <param name="requiredLength">The length the call reported as needed (meaningful on a length mismatch).</param>
    /// <returns>The <c>NTSTATUS</c>; 0 on success, <c>STATUS_INFO_LENGTH_MISMATCH</c> when the buffer is too small.</returns>
    int QueryProcessInformation(Span<byte> buffer, out uint requiredLength);

    /// <summary><c>PdhOpenQueryW</c> on the real-time data source.</summary>
    /// <param name="query">Receives the query handle.</param>
    /// <returns>The <c>PDH_STATUS</c>; 0 on success.</returns>
    int PdhOpenQuery(out nint query);

    /// <summary><c>PdhAddEnglishCounterW</c> (locale-independent counter path).</summary>
    /// <param name="query">The query handle.</param>
    /// <param name="counterPath">English counter path, wildcards allowed.</param>
    /// <param name="counter">Receives the counter handle.</param>
    /// <returns>The <c>PDH_STATUS</c>; 0 on success.</returns>
    int PdhAddEnglishCounter(nint query, string counterPath, out nint counter);

    /// <summary><c>PdhCollectQueryData</c>.</summary>
    /// <param name="query">The query handle.</param>
    /// <returns>The <c>PDH_STATUS</c>; 0 on success.</returns>
    int PdhCollectQueryData(nint query);

    /// <summary>
    /// <c>PdhGetFormattedCounterArrayW(PDH_FMT_DOUBLE | PDH_FMT_NOCAP100)</c>: <see cref="PdhCounterValueItem"/>
    /// records followed by the instance names they point to.
    /// </summary>
    /// <param name="counter">The counter handle.</param>
    /// <param name="buffer">Unmanaged (address-stable) buffer that receives the items.</param>
    /// <param name="requiredSize">The size in bytes the call needs (meaningful on <c>PDH_MORE_DATA</c>).</param>
    /// <param name="itemCount">Number of items written.</param>
    /// <returns>The <c>PDH_STATUS</c>; 0 on success, <c>PDH_MORE_DATA</c> when the buffer is too small.</returns>
    int PdhGetFormattedCounterArrayDouble(nint counter, Span<byte> buffer, out uint requiredSize, out uint itemCount);

    /// <summary><c>PdhCloseQuery</c> (also releases the query's counters).</summary>
    /// <param name="query">The query handle.</param>
    /// <returns>The <c>PDH_STATUS</c>; 0 on success.</returns>
    int PdhCloseQuery(nint query);

    /// <summary>
    /// <c>GetIfTable2</c> + <c>FreeMibTable</c>: copies the interface table into <paramref name="rows"/>. Rows that
    /// do not fit are dropped; the native table is always freed before returning.
    /// </summary>
    /// <param name="rows">Receives the interface rows.</param>
    /// <param name="count">Number of rows written.</param>
    /// <returns>The Win32 error code; 0 on success.</returns>
    int GetInterfaceTable(Span<NetworkInterfaceRow> rows, out int count);

    /// <summary><c>GetIfEntry2</c> for one interface.</summary>
    /// <param name="interfaceLuid">The interface LUID.</param>
    /// <param name="row">Receives the row.</param>
    /// <returns>The Win32 error code; 0 on success.</returns>
    int GetInterfaceEntry(ulong interfaceLuid, out NetworkInterfaceRow row);

    /// <summary><c>GetLogicalDrives</c>: bit 0 = A:, bit 25 = Z:.</summary>
    uint GetLogicalDrives();

    /// <summary><c>GetDriveTypeW</c> (<c>DRIVE_FIXED</c> = 3).</summary>
    /// <param name="rootPath">Root path such as <c>C:\</c>.</param>
    uint GetDriveType(string rootPath);

    /// <summary><c>GetDiskFreeSpaceExW</c>.</summary>
    /// <param name="rootPath">Root path such as <c>C:\</c>.</param>
    /// <param name="freeBytesAvailableToCaller">Free bytes available to the calling user.</param>
    /// <param name="totalBytes">Total size visible to the calling user.</param>
    /// <returns><see langword="true"/> on success.</returns>
    bool GetDiskFreeSpace(string rootPath, out ulong freeBytesAvailableToCaller, out ulong totalBytes);

    /// <summary><c>GlobalMemoryStatusEx</c>: machine-wide physical memory.</summary>
    /// <param name="totalBytes">Installed physical memory visible to the OS (<c>ullTotalPhys</c>).</param>
    /// <param name="availableBytes">Physical memory available right now (<c>ullAvailPhys</c>).</param>
    /// <returns><see langword="true"/> on success; both values are 0 on failure.</returns>
    bool GetPhysicalMemory(out ulong totalBytes, out ulong availableBytes);

    /// <summary><c>GetAdaptersAddresses</c>: chained <see cref="IpAdapterAddresses"/> records.</summary>
    /// <param name="family">Address family (<c>AF_INET</c> = 2).</param>
    /// <param name="flags"><c>GAA_FLAG_*</c>.</param>
    /// <param name="buffer">Unmanaged (address-stable) buffer that receives the list.</param>
    /// <param name="requiredSize">The size the call needs (meaningful on <c>ERROR_BUFFER_OVERFLOW</c>).</param>
    /// <returns>The Win32 error code; 0 on success, 111 (<c>ERROR_BUFFER_OVERFLOW</c>) when too small.</returns>
    uint GetAdaptersAddresses(uint family, uint flags, Span<byte> buffer, out uint requiredSize);

    /// <summary><c>IcmpCreateFile</c>.</summary>
    /// <returns>The ICMP handle, or 0/-1 (<c>INVALID_HANDLE_VALUE</c>) on failure.</returns>
    nint IcmpCreateFile();

    /// <summary><c>IcmpCloseHandle</c>.</summary>
    /// <param name="icmpHandle">The handle from <see cref="IcmpCreateFile"/>.</param>
    /// <returns><see langword="true"/> on success.</returns>
    bool IcmpCloseHandle(nint icmpHandle);

    /// <summary>
    /// <c>IcmpSendEcho2</c> in asynchronous (event) mode: for every accepted request <paramref name="completion"/>
    /// is signalled once the reply, the timeout or an error has been written into <paramref name="replyBuffer"/>.
    /// </summary>
    /// <param name="icmpHandle">The handle from <see cref="IcmpCreateFile"/>.</param>
    /// <param name="completion">Event signalled on completion; must stay alive until it is signalled.</param>
    /// <param name="destination">IPv4 destination, network byte order as laid out in memory.</param>
    /// <param name="requestData">Unmanaged payload.</param>
    /// <param name="requestSize">Payload size.</param>
    /// <param name="replyBuffer">Unmanaged reply buffer; must stay allocated until <paramref name="completion"/> is signalled.</param>
    /// <param name="replySize">Reply buffer size.</param>
    /// <param name="timeoutMs">Timeout in milliseconds.</param>
    /// <param name="lastError">The thread's last Win32 error after the call (997 = <c>ERROR_IO_PENDING</c>: accepted).</param>
    /// <returns>The native return value (0 in asynchronous mode).</returns>
    uint IcmpSendEcho2(
        nint icmpHandle,
        EventWaitHandle completion,
        uint destination,
        nint requestData,
        ushort requestSize,
        nint replyBuffer,
        uint replySize,
        uint timeoutMs,
        out int lastError);

    /// <summary><c>IcmpParseReplies</c>: number of <see cref="IcmpEchoReply"/> records in the buffer.</summary>
    /// <param name="replyBuffer">The reply buffer passed to <see cref="IcmpSendEcho2"/>.</param>
    /// <param name="replySize">Its size.</param>
    uint IcmpParseReplies(nint replyBuffer, uint replySize);
}
