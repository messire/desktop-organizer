namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// Free/total space of the fixed drives. Each pass reads the logical-drive mask; the fixed drives are re-detected
/// (<see cref="ISystemMetricsApi.GetDriveType"/>) only when the mask changed. The 26 root strings are created once
/// per process, so steady state allocates nothing. A drive whose query fails is reported as not available — never
/// as an exception.
/// </summary>
internal sealed class DiskSampler : ISystemMetricsSampler
{
    /// <summary>Maximum number of drives (A–Z).</summary>
    public const int MaxDrives = 26;

    private const uint DriveFixed = 3;

    private static readonly string[] Roots = CreateRoots();

    private readonly ISystemMetricsApi _api;
    private readonly int[] _driveIndexes = new int[MaxDrives];
    private readonly DiskSpace[] _drives = new DiskSpace[MaxDrives];
    private bool _hasMask;
    private uint _lastMask;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskSampler"/> class.
    /// </summary>
    /// <param name="api">Native layer.</param>
    public DiskSampler(ISystemMetricsApi api)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
    }

    /// <inheritdoc />
    public TimeSpan Period => TimeSpan.FromSeconds(30);

    /// <summary>Gets the number of fixed drives, in letter order.</summary>
    public int DriveCount { get; private set; }

    /// <summary>Gets the latest values of a drive.</summary>
    /// <param name="index">Index in [0, <see cref="DriveCount"/>).</param>
    public DiskSpace GetDrive(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, DriveCount);
        return _drives[index];
    }

    /// <inheritdoc />
    public void Sample(long timestamp)
    {
        var mask = _api.GetLogicalDrives();
        if (!_hasMask || mask != _lastMask)
        {
            DetectFixedDrives(mask);
            _hasMask = true;
            _lastMask = mask;
        }

        for (var i = 0; i < DriveCount; i++)
        {
            var driveIndex = _driveIndexes[i];
            var letter = (char)('A' + driveIndex);
            _drives[i] = _api.GetDiskFreeSpace(Roots[driveIndex], out var free, out var total)
                ? new DiskSpace(letter, true, free, total)
                : new DiskSpace(letter, false, 0, 0);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // Managed buffers only; nothing to release.
    }

    private static string[] CreateRoots()
    {
        var roots = new string[MaxDrives];
        for (var i = 0; i < MaxDrives; i++)
        {
            roots[i] = string.Concat(((char)('A' + i)).ToString(), @":\");
        }

        return roots;
    }

    private void DetectFixedDrives(uint mask)
    {
        var n = 0;
        for (var i = 0; i < MaxDrives; i++)
        {
            if ((mask & (1u << i)) != 0 && _api.GetDriveType(Roots[i]) == DriveFixed)
            {
                _driveIndexes[n++] = i;
            }
        }

        DriveCount = n;
    }
}
