namespace DesktopOrganizer.Services.Abstractions;

/// <summary>
/// Latest system-monitor values (docs/PLANS/system-monitor-plan.md §1.1). A reusable, fully preallocated object:
/// the consumer creates one, passes it to <see cref="ISystemMetricsService.TryCopyLatest"/> on every refresh and
/// reads it on its own thread. <see cref="CopyFrom"/> and the service's copy never allocate in steady state
/// (strings are shared by reference, name buffers are reused). Every section has a <c>Has…</c> flag: when it is
/// <see langword="false"/> the section's other values are meaningless ("n/a" in the UI).
/// </summary>
public sealed class SystemMetricsSnapshot
{
    /// <summary>Maximum number of per-core values (one processor group).</summary>
    public const int MaxCores = 64;

    /// <summary>Number of entries in each top list.</summary>
    public const int TopCount = 10;

    /// <summary>Maximum number of drives (A–Z).</summary>
    public const int MaxDisks = 26;

    private readonly double[] _coreUsage = new double[MaxCores];
    private readonly SystemMetricsDiskInfo[] _disks = new SystemMetricsDiskInfo[MaxDisks];

    /// <summary>Gets the version of the published values this snapshot holds (0 = never filled).</summary>
    public long Version { get; internal set; }

    /// <summary>Gets a value indicating whether the CPU section holds a measured value.</summary>
    public bool HasCpu { get; private set; }

    /// <summary>Gets the number of cores in <see cref="CoreUsage"/>.</summary>
    public int CoreCount { get; private set; }

    /// <summary>Gets the load of all cores together, 0..1.</summary>
    public double TotalCpuUsage { get; private set; }

    /// <summary>Gets the per-core load, 0..1, <see cref="CoreCount"/> entries.</summary>
    public ReadOnlySpan<double> CoreUsage => _coreUsage.AsSpan(0, CoreCount);

    /// <summary>Gets a value indicating whether <see cref="TopCpu"/> holds a measured pass.</summary>
    public bool HasTopCpu { get; internal set; }

    /// <summary>Gets a value indicating whether <see cref="TopRam"/> holds a measured pass.</summary>
    public bool HasTopRam { get; internal set; }

    /// <summary>Gets a value indicating whether <see cref="TopGpu"/> holds a measured pass (it may be empty: idle GPU).</summary>
    public bool HasTopGpu { get; internal set; }

    /// <summary>Gets a value indicating whether the machine's physical memory figures are measured (sampled with the process lists).</summary>
    public bool HasMemory { get; private set; }

    /// <summary>Gets the installed physical memory in bytes.</summary>
    public long MemoryTotalBytes { get; private set; }

    /// <summary>Gets the physical memory in use machine-wide (total minus available) in bytes.</summary>
    public long MemoryUsedBytes { get; private set; }

    /// <summary>Gets the top processes by CPU share (value 0..1 of the machine).</summary>
    public SystemMetricsTopList TopCpu { get; } = new(TopCount);

    /// <summary>Gets the top processes by private working set (value in bytes).</summary>
    public SystemMetricsTopList TopRam { get; } = new(TopCount);

    /// <summary>Gets the top processes by GPU utilisation (value 0..1).</summary>
    public SystemMetricsTopList TopGpu { get; } = new(TopCount);

    /// <summary>Gets a value indicating whether the network section holds a measured rate.</summary>
    public bool HasNet { get; private set; }

    /// <summary>Gets the download rate in bytes per second.</summary>
    public double NetDownBytesPerSecond { get; private set; }

    /// <summary>Gets the upload rate in bytes per second.</summary>
    public double NetUpBytesPerSecond { get; private set; }

    /// <summary>
    /// Gets a counter that grows by one each time the network sampler actually ran (never on a publish caused by
    /// another section). A consumer that keeps a rate history adds a point only when this changed.
    /// </summary>
    public long NetSequence { get; internal set; }

    /// <summary>Gets a value indicating whether the disk section has been measured (it may list no drives).</summary>
    public bool HasDisks { get; private set; }

    /// <summary>Gets the number of fixed drives, in letter order.</summary>
    public int DiskCount { get; private set; }

    /// <summary>Gets a value indicating whether a LAN address is known.</summary>
    public bool HasLanIp { get; private set; }

    /// <summary>Gets the LAN IPv4 address in network byte order as laid out in memory (0 = none).</summary>
    public uint LanAddress { get; private set; }

    /// <summary>Gets the LAN address as dotted quad; formatted once per change, <see langword="null"/> when <see cref="HasLanIp"/> is <see langword="false"/>.</summary>
    public string? LanIp { get; private set; }

    /// <summary>Gets a value indicating whether a WAN address is known.</summary>
    public bool HasWanIp { get; private set; }

    /// <summary>Gets the WAN address (validated IP text), <see langword="null"/> when <see cref="HasWanIp"/> is <see langword="false"/>.</summary>
    public string? WanIp { get; private set; }

    /// <summary>Gets a value indicating whether an approximate position of the WAN address is known (it comes with the WAN lookup).</summary>
    public bool HasLocation { get; private set; }

    /// <summary>Gets the approximate position of the WAN address; meaningless when <see cref="HasLocation"/> is <see langword="false"/>.</summary>
    public GeoPoint Location { get; private set; }

    /// <summary>Gets a value indicating whether the ping section has a completed request.</summary>
    public bool HasPing { get; private set; }

    /// <summary>Gets the outcome of the latest ping.</summary>
    public SystemMetricsPingStatus PingStatus { get; private set; }

    /// <summary>Gets the round-trip time in milliseconds when <see cref="PingStatus"/> is <see cref="SystemMetricsPingStatus.Reply"/>; otherwise -1.</summary>
    public int PingRoundTripMs { get; private set; } = -1;

    /// <summary>Gets one drive.</summary>
    /// <param name="index">Index in [0, <see cref="DiskCount"/>).</param>
    /// <returns>The drive values.</returns>
    public SystemMetricsDiskInfo GetDisk(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, DiskCount);
        return _disks[index];
    }

    /// <summary>Makes this snapshot equal to <paramref name="source"/>. Allocation-free in steady state.</summary>
    /// <param name="source">The snapshot to copy.</param>
    public void CopyFrom(SystemMetricsSnapshot source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(source, this))
        {
            return;
        }

        Version = source.Version;
        SetCpu(source.HasCpu, source.TotalCpuUsage, source.CoreUsage);
        HasTopCpu = source.HasTopCpu;
        TopCpu.CopyFrom(source.TopCpu);
        SetMemory(source.HasMemory, source.MemoryTotalBytes, source.MemoryUsedBytes);
        HasTopRam = source.HasTopRam;
        TopRam.CopyFrom(source.TopRam);
        HasTopGpu = source.HasTopGpu;
        TopGpu.CopyFrom(source.TopGpu);
        SetNet(source.HasNet, source.NetDownBytesPerSecond, source.NetUpBytesPerSecond);
        NetSequence = source.NetSequence;
        HasDisks = source.HasDisks;
        DiskCount = source.DiskCount;
        Array.Copy(source._disks, _disks, source.DiskCount);
        SetLan(source.HasLanIp, source.LanAddress, source.LanIp);
        SetWan(source.WanIp, source.HasLocation ? source.Location : null);
        SetPing(source.HasPing, source.PingStatus, source.PingRoundTripMs);
    }

    /// <summary>Sets the CPU section (service side).</summary>
    /// <param name="has">Whether a delta was measured.</param>
    /// <param name="total">Total load, 0..1.</param>
    /// <param name="cores">Per-core load, 0..1.</param>
    internal void SetCpu(bool has, double total, ReadOnlySpan<double> cores)
    {
        HasCpu = has;
        TotalCpuUsage = total;
        var n = Math.Min(cores.Length, MaxCores);
        cores[..n].CopyTo(_coreUsage);
        CoreCount = n;
    }

    /// <summary>Sets the physical-memory figures (service side).</summary>
    /// <param name="has">Whether the figures were measured.</param>
    /// <param name="total">Installed physical memory, bytes.</param>
    /// <param name="used">Physical memory in use, bytes.</param>
    internal void SetMemory(bool has, long total, long used)
    {
        HasMemory = has;
        MemoryTotalBytes = has ? total : 0;
        MemoryUsedBytes = has ? used : 0;
    }

    /// <summary>Sets the network section (service side).</summary>
    /// <param name="has">Whether a rate was measured.</param>
    /// <param name="down">Download, bytes per second.</param>
    /// <param name="up">Upload, bytes per second.</param>
    internal void SetNet(bool has, double down, double up)
    {
        HasNet = has;
        NetDownBytesPerSecond = has ? down : 0;
        NetUpBytesPerSecond = has ? up : 0;
    }

    /// <summary>Sets the disk section from the measured drives (service side).</summary>
    /// <param name="disks">The drives, in letter order.</param>
    internal void SetDisks(ReadOnlySpan<SystemMetricsDiskInfo> disks)
    {
        var n = Math.Min(disks.Length, MaxDisks);
        disks[..n].CopyTo(_disks);
        DiskCount = n;
        HasDisks = true;
    }

    /// <summary>Sets the LAN section; <paramref name="text"/> is the already formatted address (service side).</summary>
    /// <param name="has">Whether an address is known.</param>
    /// <param name="address">Address in network byte order.</param>
    /// <param name="text">Dotted-quad text.</param>
    internal void SetLan(bool has, uint address, string? text)
    {
        HasLanIp = has;
        LanAddress = has ? address : 0;
        LanIp = has ? text : null;
    }

    /// <summary>Sets the WAN section; <see langword="null"/> clears it (service side).</summary>
    /// <param name="text">The address text, or null.</param>
    /// <param name="location">The approximate position of the address, or null when unknown.</param>
    internal void SetWan(string? text, GeoPoint? location = null)
    {
        HasWanIp = text is not null;
        WanIp = text;
        HasLocation = text is not null && location is not null;
        Location = HasLocation ? location!.Value : default;
    }

    /// <summary>Sets the ping section (service side).</summary>
    /// <param name="has">Whether a request completed.</param>
    /// <param name="status">The outcome.</param>
    /// <param name="roundTripMs">Round trip in milliseconds.</param>
    internal void SetPing(bool has, SystemMetricsPingStatus status, int roundTripMs)
    {
        HasPing = has;
        PingStatus = has ? status : SystemMetricsPingStatus.Unknown;
        PingRoundTripMs = has && status == SystemMetricsPingStatus.Reply ? roundTripMs : -1;
    }

    /// <summary>Marks the sections of <paramref name="sections"/> as having no value (their sampler was stopped).</summary>
    /// <param name="sections">Sections to clear.</param>
    internal void Clear(SystemMetricsDemand sections)
    {
        if ((sections & SystemMetricsDemand.Cpu) != 0)
        {
            SetCpu(false, 0, default);
        }

        if ((sections & SystemMetricsDemand.Processes) != 0)
        {
            HasTopCpu = false;
            HasTopRam = false;
            SetMemory(false, 0, 0);
            TopCpu.Clear();
            TopRam.Clear();
        }

        if ((sections & SystemMetricsDemand.Gpu) != 0)
        {
            HasTopGpu = false;
            TopGpu.Clear();
        }

        if ((sections & SystemMetricsDemand.Net) != 0)
        {
            SetNet(false, 0, 0);
        }

        if ((sections & SystemMetricsDemand.Disk) != 0)
        {
            HasDisks = false;
            DiskCount = 0;
        }

        if ((sections & SystemMetricsDemand.Ping) != 0)
        {
            SetPing(false, SystemMetricsPingStatus.Unknown, -1);
        }

        if ((sections & SystemMetricsDemand.LanIp) != 0)
        {
            SetLan(false, 0, null);
        }

        if ((sections & SystemMetricsDemand.WanIp) != 0)
        {
            SetWan(null);
        }
    }
}
