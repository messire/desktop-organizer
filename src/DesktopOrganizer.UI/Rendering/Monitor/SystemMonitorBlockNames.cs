using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>
/// The block names of the system monitor (<c>pages.items[].systemMonitor.blocks</c>, docs/PLANS/system-monitor-plan.md §1.1)
/// and what each of them needs from <see cref="ISystemMetricsService"/>. Names are compared case-insensitively; a name
/// this build does not know is skipped when rendering (and kept in the persisted list by the model).
/// </summary>
internal static class SystemMonitorBlockNames
{
    /// <summary>Clock and date.</summary>
    public const string Clock = "clock";

    /// <summary>Fixed-drive usage bars.</summary>
    public const string Disks = "disks";

    /// <summary>Per-core CPU bars.</summary>
    public const string Cpu = "cpu";

    /// <summary>Mirrored upload/download graph.</summary>
    public const string Net = "net";

    /// <summary>Top processes by CPU.</summary>
    public const string TopCpu = "topCpu";

    /// <summary>Top processes by GPU.</summary>
    public const string TopGpu = "topGpu";

    /// <summary>Top processes by RAM.</summary>
    public const string TopRam = "topRam";

    /// <summary>LAN/WAN addresses.</summary>
    public const string Ip = "ip";

    /// <summary>Ping round trip and connection status.</summary>
    public const string Ping = "ping";

    /// <summary>Static world map.</summary>
    public const string Map = "map";

    /// <summary>Gets every block this build can draw, in default order.</summary>
    public static IReadOnlyList<string> All { get; } =
        [Clock, Disks, Cpu, Net, TopCpu, TopGpu, TopRam, Ip, Ping, Map];

    /// <summary>Gets a value indicating whether <paramref name="name"/> is a block this build can draw.</summary>
    /// <param name="name">Persisted block name.</param>
    /// <returns><see langword="true"/> for a known name.</returns>
    public static bool IsKnown(string? name) => Canonical(name) is not null;

    /// <summary>Returns the canonical spelling of <paramref name="name"/>, or <see langword="null"/> when unknown.</summary>
    /// <param name="name">Persisted block name.</param>
    /// <returns>The canonical name.</returns>
    public static string? Canonical(string? name)
    {
        foreach (var known in All)
        {
            if (string.Equals(known, name, StringComparison.OrdinalIgnoreCase))
            {
                return known;
            }
        }

        return null;
    }

    /// <summary>Returns the known, de-duplicated blocks of <paramref name="blocks"/> in their given order.</summary>
    /// <param name="blocks">Persisted block names (unknown names and duplicates are dropped).</param>
    /// <returns>Canonical names.</returns>
    public static IReadOnlyList<string> Normalize(IEnumerable<string> blocks)
    {
        var result = new List<string>();
        foreach (var canonical in blocks.Select(Canonical).OfType<string>())
        {
            if (!result.Contains(canonical))
            {
                result.Add(canonical);
            }
        }

        return result;
    }

    /// <summary>The metric sections the given blocks need while the monitor is visible.</summary>
    /// <param name="blocks">Persisted block names.</param>
    /// <param name="wanIp">Whether the WAN lookup is enabled.</param>
    /// <returns>The union of sections to lease.</returns>
    public static SystemMetricsDemand DemandFor(IEnumerable<string> blocks, bool wanIp)
    {
        var demand = SystemMetricsDemand.None;
        foreach (var block in Normalize(blocks))
        {
            demand |= block switch
            {
                Disks => SystemMetricsDemand.Disk,
                Cpu => SystemMetricsDemand.Cpu,
                Net => SystemMetricsDemand.Net,
                TopCpu => SystemMetricsDemand.Processes | SystemMetricsDemand.Cpu,
                TopRam => SystemMetricsDemand.Processes,
                TopGpu => SystemMetricsDemand.Gpu,
                Ip => SystemMetricsDemand.LanIp | (wanIp ? SystemMetricsDemand.WanIp : SystemMetricsDemand.None),
                Ping => SystemMetricsDemand.Ping,

                // The map's "you are here" dot comes with the WAN lookup, so it is requested only when that is enabled.
                Map => wanIp ? SystemMetricsDemand.WanIp : SystemMetricsDemand.None,
                _ => SystemMetricsDemand.None,
            };
        }

        return demand;
    }

    /// <summary>The localization key of a block's display name in the settings section.</summary>
    /// <param name="block">Canonical block name.</param>
    /// <returns>The RESX key.</returns>
    public static string LabelKey(string block) => block switch
    {
        Clock => "SystemMonitor_Block_Clock",
        Disks => "SystemMonitor_Block_Disks",
        Cpu => "SystemMonitor_Block_Cpu",
        Net => "SystemMonitor_Block_Net",
        TopCpu => "SystemMonitor_Block_TopCpu",
        TopGpu => "SystemMonitor_Block_TopGpu",
        TopRam => "SystemMonitor_Block_TopRam",
        Ip => "SystemMonitor_Block_Ip",
        Ping => "SystemMonitor_Block_Ping",
        Map => "SystemMonitor_Block_Map",
        _ => "SystemMonitor_Block_Clock",
    };
}
