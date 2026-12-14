using DesktopOrganizer.Services.Models.SystemMetrics;

namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// Per-core CPU load from <see cref="ISystemMetricsApi.QueryProcessorPerformance"/>. Busy share of a core =
/// 1 − Δidle / Δ(kernel + user) (kernel time includes idle). All arrays are sized once for
/// <see cref="MaxCores"/>. The first successful sample only primes the deltas (<see cref="HasValue"/> stays
/// <see langword="false"/>); a failed query drops the values and the priming.
/// </summary>
/// <remarks>
/// Class 8 reports the processors of the calling thread's processor group only (≤ 64 logical CPUs) —
/// the plan's "bars per core, up to 64". MANUAL VERIFY (Win10/Win11): machines with more than one processor group.
/// </remarks>
internal sealed class CpuCoreSampler : ISystemMetricsSampler
{
    /// <summary>Maximum number of reported cores (one processor group).</summary>
    public const int MaxCores = 64;

    private readonly ISystemMetricsApi _api;
    private readonly ProcessorPerformanceInformation[] _buffer = new ProcessorPerformanceInformation[MaxCores];
    private readonly long[] _lastIdle = new long[MaxCores];
    private readonly long[] _lastTotal = new long[MaxCores];
    private readonly double[] _usage = new double[MaxCores];
    private bool _primed;

    /// <summary>
    /// Initializes a new instance of the <see cref="CpuCoreSampler"/> class.
    /// </summary>
    /// <param name="api">Native layer.</param>
    public CpuCoreSampler(ISystemMetricsApi api)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
    }

    /// <inheritdoc />
    public TimeSpan Period => TimeSpan.FromSeconds(1);

    /// <summary>Gets the number of cores of the latest successful query (0 before the first one).</summary>
    public int CoreCount { get; private set; }

    /// <summary>Gets a value indicating whether <see cref="TotalUsage"/> and <see cref="CoreUsage"/> hold a measured delta.</summary>
    public bool HasValue { get; private set; }

    /// <summary>Gets the load of all reported cores together, 0..1.</summary>
    public double TotalUsage { get; private set; }

    /// <summary>Gets the per-core load, 0..1, <see cref="CoreCount"/> entries; valid until the next sample.</summary>
    public ReadOnlySpan<double> CoreUsage => _usage.AsSpan(0, CoreCount);

    /// <summary>Gets the number of failed queries since construction (diagnostics).</summary>
    public long Failures { get; private set; }

    /// <inheritdoc />
    public void Sample(long timestamp)
    {
        if (_api.QueryProcessorPerformance(_buffer, out var count) != 0 || count <= 0)
        {
            Failures++;
            Reset();
            return;
        }

        if (count != CoreCount)
        {
            // The processor set changed (or this is the first query): deltas against old cores are meaningless.
            _primed = false;
        }

        CoreCount = Math.Min(count, MaxCores);
        long sumBusy = 0;
        long sumTotal = 0;
        for (var i = 0; i < CoreCount; i++)
        {
            ref readonly var p = ref _buffer[i];
            var total = p.KernelTime + p.UserTime;
            var idle = p.IdleTime;
            if (_primed)
            {
                var dTotal = total - _lastTotal[i];
                var dIdle = idle - _lastIdle[i];
                _usage[i] = dTotal > 0 ? Math.Clamp(1.0 - ((double)dIdle / dTotal), 0, 1) : 0;
                sumBusy += Math.Max(0, dTotal - dIdle);
                sumTotal += Math.Max(0, dTotal);
            }
            else
            {
                _usage[i] = 0;
            }

            _lastTotal[i] = total;
            _lastIdle[i] = idle;
        }

        HasValue = _primed;
        TotalUsage = _primed && sumTotal > 0 ? Math.Clamp((double)sumBusy / sumTotal, 0, 1) : 0;
        _primed = true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // Managed buffers only; nothing to release.
    }

    private void Reset()
    {
        _primed = false;
        HasValue = false;
        TotalUsage = 0;
        Array.Clear(_usage);
    }
}
