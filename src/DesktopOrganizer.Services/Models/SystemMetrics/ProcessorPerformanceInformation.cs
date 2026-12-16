namespace DesktopOrganizer.Services.Models.SystemMetrics;

/// <summary>
/// <c>SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION</c> (<c>NtQuerySystemInformation</c> class 8): cumulative times
/// of one logical processor in 100 ns units. <see cref="KernelTime"/> includes <see cref="IdleTime"/>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ProcessorPerformanceInformation
{
    /// <summary>Cumulative idle time.</summary>
    public long IdleTime;

    /// <summary>Cumulative kernel time (idle included).</summary>
    public long KernelTime;

    /// <summary>Cumulative user time.</summary>
    public long UserTime;

    /// <summary>Cumulative DPC time (reserved).</summary>
    public long DpcTime;

    /// <summary>Cumulative interrupt time (reserved).</summary>
    public long InterruptTime;

    /// <summary>Interrupt count (reserved).</summary>
    public uint InterruptCount;
}
