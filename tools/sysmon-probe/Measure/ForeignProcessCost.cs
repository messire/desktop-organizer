using System.Globalization;
using System.Text;

namespace SysmonProbe.Measure;

/// <summary>
/// CPU% / working set / private bytes of a foreign process (e.g. Rainmeter.exe), taken from the same
/// SystemProcessInformation snapshot the process sampler already walks — no Process API, no extra syscall.
/// CPU is the sum of per-tick (kernel + user) deltas of all matching instances during the steady window,
/// normalised to the whole machine; the first steady tick may include up to one sampler period of pre-window time.
/// </summary>
internal sealed class ForeignProcessCost
{
    private long tickCpu;
    private long tickWorkingSet;
    private long tickPrivate;
    private int tickInstances;

    public ForeignProcessCost(string imageName)
    {
        this.ImageName = imageName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? imageName : imageName + ".exe";
    }

    public string ImageName { get; }

    public bool Recording { get; set; }

    public long CpuTime100Ns { get; private set; }

    public long LastWorkingSet { get; private set; }

    public long LastPrivate { get; private set; }

    public int LastInstances { get; private set; }

    public bool EverSeen { get; private set; }

    public bool Matches(ReadOnlySpan<char> imageName) => imageName.Equals(this.ImageName, StringComparison.OrdinalIgnoreCase);

    public void BeginTick()
    {
        this.tickCpu = 0;
        this.tickWorkingSet = 0;
        this.tickPrivate = 0;
        this.tickInstances = 0;
    }

    public void Add(long cpuDelta100Ns, long workingSet, long privateBytes)
    {
        this.tickCpu += cpuDelta100Ns;
        this.tickWorkingSet += workingSet;
        this.tickPrivate += privateBytes;
        this.tickInstances++;
    }

    public void EndTick()
    {
        if (this.tickInstances > 0)
        {
            this.EverSeen = true;
        }

        this.LastInstances = this.tickInstances;
        this.LastWorkingSet = this.tickWorkingSet;
        this.LastPrivate = this.tickPrivate;
        if (this.Recording)
        {
            this.CpuTime100Ns += this.tickCpu;
        }
    }

    /// <summary>Report time only.</summary>
    public double CpuPercent(double steadySeconds, int logicalCores) =>
        steadySeconds <= 0 ? 0 : this.CpuTime100Ns / (steadySeconds * 1e7 * logicalCores) * 100.0;

    /// <summary>Report time only.</summary>
    public void Append(StringBuilder sb, double steadySeconds, int logicalCores)
    {
        if (!this.EverSeen)
        {
            sb.Append("not running");
            return;
        }

        sb.Append("cpu%=").Append(this.CpuPercent(steadySeconds, logicalCores).ToString("0.000", CultureInfo.InvariantCulture))
          .Append("  ws=").Append(Report.Mb(this.LastWorkingSet))
          .Append("  private=").Append(Report.Mb(this.LastPrivate))
          .Append("  instances=").Append(this.LastInstances.ToString(CultureInfo.InvariantCulture));
    }
}
