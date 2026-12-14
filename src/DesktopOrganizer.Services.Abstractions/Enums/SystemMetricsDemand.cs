namespace DesktopOrganizer.Services.Abstractions;

/// <summary>
/// The metric sections a consumer of <see cref="ISystemMetricsService"/> needs. A section is sampled only
/// while at least one lease asks for it (docs/PLANS/system-monitor-plan.md §1.1).
/// </summary>
[Flags]
public enum SystemMetricsDemand
{
    /// <summary>Nothing; a lease with this value is a no-op.</summary>
    None = 0,

    /// <summary>Total and per-core CPU load (1 s).</summary>
    Cpu = 1 << 0,

    /// <summary>Top-10 processes by CPU and by RAM (2 s).</summary>
    Processes = 1 << 1,

    /// <summary>Top-10 processes by GPU utilisation (2 s); implies the process sampler for image names.</summary>
    Gpu = 1 << 2,

    /// <summary>Network throughput, download and upload (1 s).</summary>
    Net = 1 << 3,

    /// <summary>Free/total space of the fixed drives (30 s).</summary>
    Disk = 1 << 4,

    /// <summary>Round-trip time to the ping host (5 s).</summary>
    Ping = 1 << 5,

    /// <summary>LAN IPv4 address (60 s).</summary>
    LanIp = 1 << 6,

    /// <summary>WAN IP address: one HTTPS request to a third-party service every 15 minutes. Privacy-relevant, opt-in only.</summary>
    WanIp = 1 << 7,
}
