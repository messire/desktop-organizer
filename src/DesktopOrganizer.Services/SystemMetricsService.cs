using System.Diagnostics;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Services.Tools.SystemMetrics;

namespace DesktopOrganizer.Services;

/// <summary>
/// The system-monitor metrics source (docs/PLANS/system-monitor-plan.md §1.1, P2). One dedicated background
/// thread owns every sampler: it creates a sampler when the first lease asks for its section, drops it
/// (<see cref="IDisposable.Dispose"/> included — <see cref="PingSampler"/> may block ~3 s, which is why it happens
/// here and not on the caller) when the last lease goes, runs the samplers whose deadline has come and publishes the
/// result into one snapshot under a lock. With no lease the thread waits on an event with an infinite timeout: no
/// timer, no wake-ups. Nothing is ever posted to a dispatcher; consumers poll <see cref="TryCopyLatest"/>.
/// </summary>
/// <remarks>
/// <para>
/// Scheduling is deadline based (every sampler has its own period, §0.2 of the plan). <see cref="ProcessSampler"/>
/// always runs before <see cref="GpuPdhSampler"/> in the same pass, and the GPU sampler's pass forces a process pass,
/// so the PID → name mapping it reads is never older than the pass it publishes. Demanding only
/// <see cref="SystemMetricsDemand.Gpu"/> creates the process sampler for the names but publishes no process lists.
/// </para>
/// <para>
/// A sampler that throws is counted (<see cref="SamplerFailures"/>), logged once per section and left in place; the
/// thread never dies. A request to the ping host is answered on a thread-pool thread, so one extra publish is
/// scheduled shortly after each ping request instead of waiting for the next pass.
/// </para>
/// </remarks>
internal sealed class SystemMetricsService : ISystemMetricsService, IDisposable
{
    private const string LogSource = nameof(SystemMetricsService);
    private const int SlotCount = 7;
    private const int CpuSlot = 0;
    private const int ProcessSlot = 1;
    private const int GpuSlot = 2;
    private const int NetSlot = 3;
    private const int DiskSlot = 4;
    private const int PingSlot = 5;
    private const int LanSlot = 6;
    private const int UnexpectedFailureBackoffMs = 1000;

    // Index order is sampling order: ProcessSampler (1) before GpuPdhSampler (2).
    private static readonly SystemMetricsDemand[] SlotKinds =
    {
        SystemMetricsDemand.Cpu,
        SystemMetricsDemand.Processes,
        SystemMetricsDemand.Gpu,
        SystemMetricsDemand.Net,
        SystemMetricsDemand.Disk,
        SystemMetricsDemand.Ping,
        SystemMetricsDemand.LanIp,
    };

    // Dispose runs on the UI thread at shutdown: bounded. The ping sampler is not waited for there (see Shutdown), so the
    // thread normally ends well within this; if not, it is a background thread and finishes on its own.
    private static readonly TimeSpan DisposeJoinTimeout = TimeSpan.FromSeconds(1);

    // Deadlines closer than this to "now" are run in the current pass instead of costing a wake-up of their own.
    private static readonly TimeSpan MergeWindow = TimeSpan.FromMilliseconds(10);

    private readonly ISystemMetricsApi _api;
    private readonly IAppLog _log;
    private readonly IWanIpSource _wan;
    private readonly double _periodScale;
    private readonly long _pingReadDelayTicks;
    private readonly long _mergeWindowTicks;

    // _gate guards the lease list, the derived demand, the thread and the wake event's lifetime.
    private readonly object _gate = new();
    private readonly List<Lease> _leases = new();
    private readonly AutoResetEvent _wake = new(false);

    // _publishLock guards the published snapshot and its version; the rest is touched by the sampling thread only.
    private readonly object _publishLock = new();
    private readonly SystemMetricsSnapshot _published = new();
    private readonly Slot?[] _slots = new Slot?[SlotCount];
    private readonly SystemMetricsDiskInfo[] _diskScratch = new SystemMetricsDiskInfo[SystemMetricsSnapshot.MaxDisks];
    private SystemMetricsDemand _demand;
    private string _pingHost = ISystemMetricsService.DefaultPingHost;
    private Thread? _thread;
    private bool _disposed;
    private int _disposedFlag;

    private long _version;

    private bool _publishProcesses;
    private bool _processesPublished;
    private bool _wanRunning;
    private SystemMetricsDemand _failedCreate;
    private string? _failedPingHost;
    private SystemMetricsDemand _loggedFailure;
    private long _pingReadAt;
    private uint _lanAddress;
    private string? _lanText;
    private int _wanDirty;
    private long _tickCount;
    private long _samplerFailures;
    private long _netSequence;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMetricsService"/> class.
    /// </summary>
    /// <param name="api">Native layer shared by the samplers.</param>
    /// <param name="log">Application log for sampler failures.</param>
    public SystemMetricsService(ISystemMetricsApi api, IAppLog log)
        : this(api, log, new WanIpProvider(), 1.0)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMetricsService"/> class with replaceable collaborators (tests).
    /// </summary>
    /// <param name="api">Native layer shared by the samplers.</param>
    /// <param name="log">Application log for sampler failures.</param>
    /// <param name="wan">WAN IP source; the service owns and disposes it.</param>
    /// <param name="periodScale">Divides every sampler period and the ping read delay; 1 in production, larger only in tests.</param>
    internal SystemMetricsService(ISystemMetricsApi api, IAppLog log, IWanIpSource wan, double periodScale)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(wan);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(periodScale, 0);
        _api = api;
        _log = log;
        _wan = wan;
        _periodScale = periodScale;
        _pingReadDelayTicks = ToTicks(TimeSpan.FromMilliseconds(PingSampler.TimeoutMs + 100));
        _mergeWindowTicks = ToTicks(MergeWindow);
    }

    /// <summary>Gets the number of passes in which at least one sampler ran (diagnostics/tests).</summary>
    internal long TickCount => Interlocked.Read(ref _tickCount);

    /// <summary>Gets the number of sampler exceptions swallowed so far (diagnostics/tests).</summary>
    internal long SamplerFailures => Interlocked.Read(ref _samplerFailures);

    /// <inheritdoc />
    public IDisposable Acquire(SystemMetricsDemand demand) => Acquire(demand, null);

    /// <inheritdoc />
    public IDisposable Acquire(SystemMetricsDemand demand, string? pingHost)
    {
        if (demand == SystemMetricsDemand.None)
        {
            return NoLease.Instance;
        }

        var lease = new Lease(this, demand, string.IsNullOrWhiteSpace(pingHost) ? ISystemMetricsService.DefaultPingHost : pingHost.Trim());
        lock (_gate)
        {
            if (_disposed)
            {
                return NoLease.Instance;
            }

            _leases.Add(lease);
            RecomputeDemand();
            EnsureThread();
            _wake.Set();
        }

        return lease;
    }

    /// <inheritdoc />
    public bool TryCopyLatest(SystemMetricsSnapshot target, ref long version)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_publishLock)
        {
            if (_version == 0 || _version == version)
            {
                return false;
            }

            target.CopyFrom(_published);
            version = _version;
            return true;
        }
    }

    /// <summary>
    /// Stops the sampling thread and disposes every sampler (on that thread). Waits at most ~1 s for it: called on the
    /// UI thread at shutdown, it must not hold the exit. An in-flight ping is not waited for (its reply buffer and
    /// event are leaked until the process exits, see <see cref="PingSampler.DisposeWithoutWaiting"/>); live leases
    /// become no-ops.
    /// </summary>
    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Volatile.Write(ref _disposedFlag, 1);
            thread = _thread;
            _wake.Set();
        }

        var finished = thread is null || thread.Join(DisposeJoinTimeout);
        _wan.Dispose();
        if (finished)
        {
            lock (_gate)
            {
                _wake.Dispose();
            }
        }
    }

    private static string FormatSlot(int slot) => SlotKinds[slot].ToString();

    private static long NextDeadline(long due, long period, long now)
    {
        var next = due + period;
        return next > now ? next : now + period;
    }

    private static void Fill(SystemMetricsTopList target, TopList source)
    {
        target.Clear();
        for (var i = 0; i < source.Count; i++)
        {
            target.Add(source.ValueAt(i), source.PidAt(i), source.NameAt(i));
        }
    }

    private static SystemMetricsPingStatus Map(PingStatus status) => status switch
    {
        PingStatus.Reply => SystemMetricsPingStatus.Reply,
        PingStatus.NoReply => SystemMetricsPingStatus.NoReply,
        _ => SystemMetricsPingStatus.Unknown,
    };

    private long ToTicks(TimeSpan period)
        => Math.Max(1, (long)(period.TotalSeconds / _periodScale * Stopwatch.Frequency));

    private void Release(Lease lease)
    {
        lock (_gate)
        {
            if (!_leases.Remove(lease) || _disposed)
            {
                return;
            }

            RecomputeDemand();
            _wake.Set();
        }
    }

    // Caller holds _gate.
    private void RecomputeDemand()
    {
        var demand = SystemMetricsDemand.None;
        string? host = null;
        for (var i = _leases.Count - 1; i >= 0; i--)
        {
            var lease = _leases[i];
            demand |= lease.Demand;
            if (host is null && (lease.Demand & SystemMetricsDemand.Ping) != 0)
            {
                host = lease.PingHost; // most recent lease that pings wins
            }
        }

        _demand = demand;
        _pingHost = host ?? ISystemMetricsService.DefaultPingHost;
    }

    // Caller holds _gate.
    private void EnsureThread()
    {
        if (_thread is not null)
        {
            return;
        }

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "DesktopOrganizer.SystemMetrics",
        };
        _thread.Start();
    }

    private void OnWanChanged()
    {
        Interlocked.Exchange(ref _wanDirty, 1);
        lock (_gate)
        {
            if (!_disposed)
            {
                _wake.Set();
            }
        }
    }

    private void Run()
    {
        try
        {
            while (Volatile.Read(ref _disposedFlag) == 0)
            {
                var timeoutMs = Pass();
                _ = _wake.WaitOne(timeoutMs);
            }
        }
        finally
        {
            Shutdown();
        }
    }

    // One iteration: apply demand changes, run due samplers, publish, return how long to sleep (-1 = until woken).
    private int Pass()
    {
        try
        {
            var publish = Reconcile();
            var now = Stopwatch.GetTimestamp();
            if (Interlocked.Exchange(ref _wanDirty, 0) != 0)
            {
                publish = true;
            }

            if (_pingReadAt != 0 && now >= _pingReadAt)
            {
                _pingReadAt = 0;
                publish = true;
            }

            if (SampleDue(now))
            {
                Interlocked.Increment(ref _tickCount);
                publish = true;
            }

            if (publish)
            {
                Publish();
            }

            return TimeUntilNextDeadline(Stopwatch.GetTimestamp());
        }
        catch (Exception ex)
        {
            // Last line of defence: nothing above should throw, but the thread must not die.
            Interlocked.Increment(ref _samplerFailures);
            _log.Error(LogSource, "PassFailed", ex);
            return UnexpectedFailureBackoffMs;
        }
    }

    private bool Reconcile()
    {
        SystemMetricsDemand demand;
        string host;
        lock (_gate)
        {
            demand = _demand;
            host = _pingHost;
        }

        // Every sampler created in this pass shares one base deadline, so their periods stay in phase and they wake the
        // thread together instead of each a few microseconds apart.
        var created = Stopwatch.GetTimestamp();
        var effective = demand;
        if ((demand & SystemMetricsDemand.Gpu) != 0)
        {
            effective |= SystemMetricsDemand.Processes; // image names for the GPU list
        }

        _publishProcesses = (demand & SystemMetricsDemand.Processes) != 0;
        _failedCreate &= effective;
        var changed = false;

        // Removals run backwards so the GPU sampler (which reads the process sampler) goes first.
        for (var i = SlotCount - 1; i >= 0; i--)
        {
            var slot = _slots[i];
            if (slot is null)
            {
                continue;
            }

            var wanted = (effective & SlotKinds[i]) != 0
                && (i != PingSlot || string.Equals(((PingSampler)slot.Sampler).Host, host, StringComparison.Ordinal));
            if (!wanted)
            {
                Remove(i);
                changed = true;
            }
        }

        for (var i = 0; i < SlotCount; i++)
        {
            if (_slots[i] is null
                && (effective & SlotKinds[i]) != 0
                && (_failedCreate & SlotKinds[i]) == 0
                && !(i == PingSlot && string.Equals(_failedPingHost, host, StringComparison.Ordinal))
                && TryCreate(i, host, created))
            {
                changed = true;
            }
        }

        if (!_publishProcesses && _processesPublished)
        {
            _processesPublished = false;
            lock (_publishLock)
            {
                _published.Clear(SystemMetricsDemand.Processes);
            }

            changed = true;
        }

        var wantWan = (demand & SystemMetricsDemand.WanIp) != 0;
        if (wantWan && !_wanRunning)
        {
            _wanRunning = true;
            _wan.Start(OnWanChanged);
            Interlocked.Exchange(ref _wanDirty, 1); // publishes a value kept by an injected source
        }
        else if (!wantWan && _wanRunning)
        {
            _wanRunning = false;
            _wan.Stop();
            lock (_publishLock)
            {
                _published.Clear(SystemMetricsDemand.WanIp);
            }

            changed = true;
        }

        return changed;
    }

    private bool TryCreate(int index, string pingHost, long firstDeadline)
    {
        ISystemMetricsSampler sampler;
        try
        {
            sampler = index switch
            {
                CpuSlot => new CpuCoreSampler(_api),
                ProcessSlot => new ProcessSampler(_api),
                GpuSlot => new GpuPdhSampler(_api, _slots[ProcessSlot]?.Sampler as ProcessSampler),
                NetSlot => new NetSampler(_api),
                DiskSlot => new DiskSampler(_api),
                PingSlot => new PingSampler(_api, pingHost),
                _ => new LanIpSampler(_api),
            };
        }
        catch (Exception ex)
        {
            if (index == PingSlot)
            {
                _failedPingHost = pingHost;
            }
            else
            {
                _failedCreate |= SlotKinds[index];
            }

            ReportFailure(index, "SamplerCreateFailed", ex);
            return false;
        }

        _slots[index] = new Slot(sampler, ToTicks(sampler.Period), firstDeadline);
        return true;
    }

    private void Remove(int index, bool shuttingDown = false)
    {
        var slot = _slots[index];
        _slots[index] = null;
        if (slot is null)
        {
            return;
        }

        try
        {
            if (shuttingDown && slot.Sampler is PingSampler ping)
            {
                ping.DisposeWithoutWaiting();
            }
            else
            {
                slot.Sampler.Dispose();
            }
        }
        catch (Exception ex)
        {
            ReportFailure(index, "SamplerDisposeFailed", ex);
        }

        switch (index)
        {
            case PingSlot:
                _pingReadAt = 0;
                break;
            case LanSlot:
                _lanText = null;
                break;
            case ProcessSlot:
                _processesPublished = false;
                break;
        }

        lock (_publishLock)
        {
            _published.Clear(SlotKinds[index]);
        }
    }

    private bool SampleDue(long now)
    {
        var sampled = false;
        var forceProcesses = _slots[GpuSlot] is { } gpu && IsDue(gpu, now);
        for (var i = 0; i < SlotCount; i++)
        {
            var slot = _slots[i];
            if (slot is null || (!IsDue(slot, now) && !(i == ProcessSlot && forceProcesses)))
            {
                continue;
            }

            try
            {
                slot.Sampler.Sample(now);
                slot.HasSampled = true;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _samplerFailures);
                ReportFailure(i, "SamplerFailed", ex);
            }

            slot.NextDue = NextDeadline(slot.NextDue, slot.PeriodTicks, now);
            sampled = true;
            if (i == PingSlot)
            {
                _pingReadAt = now + _pingReadDelayTicks;
            }
            else if (i == NetSlot)
            {
                _netSequence++;
            }
        }

        return sampled;
    }

    private bool IsDue(Slot slot, long now) => slot.NextDue - now <= _mergeWindowTicks;

    private void ReportFailure(int index, string name, Exception ex)
    {
        var kind = SlotKinds[index];
        if ((_loggedFailure & kind) != 0)
        {
            return;
        }

        _loggedFailure |= kind; // once per section: a failing sampler would otherwise log every pass
        _log.Error(LogSource, name, ex, new KeyValuePair<string, object?>("section", FormatSlot(index)));
    }

    private int TimeUntilNextDeadline(long now)
    {
        var next = long.MaxValue;
        for (var i = 0; i < SlotCount; i++)
        {
            if (_slots[i] is { } slot && slot.NextDue < next)
            {
                next = slot.NextDue;
            }
        }

        if (_pingReadAt != 0 && _pingReadAt < next)
        {
            next = _pingReadAt;
        }

        if (next == long.MaxValue)
        {
            return Timeout.Infinite;
        }

        var ms = ((next - now) * 1000) / Stopwatch.Frequency;
        return (int)Math.Clamp(ms + 1, 0, int.MaxValue - 1);
    }

    private void Publish()
    {
        lock (_publishLock)
        {
            var s = _published;
            if (_slots[CpuSlot]?.Sampler is CpuCoreSampler cpu)
            {
                s.SetCpu(cpu.HasValue, cpu.TotalUsage, cpu.CoreUsage);
            }

            if (_publishProcesses && _slots[ProcessSlot]?.Sampler is ProcessSampler processes)
            {
                s.HasTopCpu = processes.HasCpuValue;
                Fill(s.TopCpu, processes.TopCpu);
                s.SetMemory(processes.HasMemory, processes.MemoryTotalBytes, processes.MemoryUsedBytes);
                s.HasTopRam = processes.LiveCount > 0;
                Fill(s.TopRam, processes.TopRam);
                _processesPublished = true;
            }

            if (_slots[GpuSlot]?.Sampler is GpuPdhSampler gpu)
            {
                s.HasTopGpu = gpu.HasValue;
                Fill(s.TopGpu, gpu.TopGpu);
            }

            if (_slots[NetSlot]?.Sampler is NetSampler net)
            {
                var n = net.Latest;
                s.SetNet(n.HasValue, n.DownBytesPerSecond, n.UpBytesPerSecond);
            }

            s.NetSequence = _netSequence;

            if (_slots[DiskSlot] is { HasSampled: true, Sampler: DiskSampler disk })
            {
                var count = disk.DriveCount;
                for (var i = 0; i < count; i++)
                {
                    var d = disk.GetDrive(i);
                    _diskScratch[i] = new SystemMetricsDiskInfo(d.Letter, d.IsAvailable, d.FreeBytes, d.TotalBytes);
                }

                s.SetDisks(_diskScratch.AsSpan(0, count));
            }

            if (_slots[LanSlot]?.Sampler is LanIpSampler lan)
            {
                var a = lan.Latest;
                if (a.IsAvailable)
                {
                    if (_lanText is null || a.Address != _lanAddress)
                    {
                        _lanAddress = a.Address;
                        _lanText = LanIpAddress.Format(a.Address); // allocates on change only
                    }

                    s.SetLan(true, a.Address, _lanText);
                }
                else
                {
                    s.SetLan(false, 0, null);
                }
            }

            if (_slots[PingSlot]?.Sampler is PingSampler ping)
            {
                var r = ping.Latest;
                s.SetPing(r.Status != PingStatus.Unknown, Map(r.Status), r.RoundTripMs);
            }

            if (_wanRunning)
            {
                s.SetWan(_wan.Latest, _wan.Location);
            }

            s.Version = ++_version;
        }
    }

    private void Shutdown()
    {
        for (var i = SlotCount - 1; i >= 0; i--)
        {
            Remove(i, shuttingDown: true);
        }

        try
        {
            _wan.Stop();
        }
        catch (Exception ex)
        {
            _log.Error(LogSource, "WanStopFailed", ex);
        }
    }

    private sealed class Slot
    {
        public Slot(ISystemMetricsSampler sampler, long periodTicks, long firstDeadline)
        {
            Sampler = sampler;
            PeriodTicks = periodTicks;
            NextDue = firstDeadline;
        }

        public ISystemMetricsSampler Sampler { get; }

        public long PeriodTicks { get; }

        public long NextDue { get; set; }

        public bool HasSampled { get; set; }
    }

    private sealed class Lease : IDisposable
    {
        private readonly SystemMetricsService _owner;
        private int _released;

        public Lease(SystemMetricsService owner, SystemMetricsDemand demand, string pingHost)
        {
            _owner = owner;
            Demand = demand;
            PingHost = pingHost;
        }

        public SystemMetricsDemand Demand { get; }

        public string PingHost { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _owner.Release(this);
            }
        }
    }

    private sealed class NoLease : IDisposable
    {
        public static readonly NoLease Instance = new();

        public void Dispose()
        {
            // Nothing was acquired.
        }
    }
}
