namespace DesktopOrganizer.Tests.Fakes;

/// <summary>
/// One process of <see cref="FakeSystemMetricsApi"/>'s <c>SystemProcessInformation</c> chain. Mutable so a test can
/// advance its CPU time between two samples.
/// </summary>
internal sealed class FakeSystemMetricsProcess
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FakeSystemMetricsProcess"/> class.
    /// </summary>
    /// <param name="pid">Process identifier.</param>
    /// <param name="createTime">Creation time (any monotonic number; part of the sampler's key).</param>
    /// <param name="name">Image name.</param>
    public FakeSystemMetricsProcess(long pid, long createTime, string name)
    {
        Pid = pid;
        CreateTime = createTime;
        Name = name;
    }

    /// <summary>Gets the process identifier.</summary>
    public long Pid { get; }

    /// <summary>Gets the creation time.</summary>
    public long CreateTime { get; }

    /// <summary>Gets the image name.</summary>
    public string Name { get; }

    /// <summary>Gets or sets the cumulative kernel time (100 ns units).</summary>
    public long KernelTime { get; set; }

    /// <summary>Gets or sets the cumulative user time (100 ns units).</summary>
    public long UserTime { get; set; }

    /// <summary>Gets or sets the private working set in bytes.</summary>
    public long PrivateBytes { get; set; }
}
