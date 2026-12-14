using System.Globalization;
using System.Text;
using static SysmonProbe.NativeMethods;

namespace SysmonProbe.Samplers;

/// <summary>
/// Free/total space of fixed drives (GetLogicalDrives + GetDriveTypeW once at start), GetDiskFreeSpaceExW every 30 s.
/// Root strings are created once; the UTF-16 string parameter is pinned by the generated stub, not copied.
/// A drive that fails is reported as n/a, never as an exception.
/// </summary>
internal sealed unsafe class DiskSampler : ISampler
{
    private readonly string[] roots;
    private readonly ulong[] free;
    private readonly ulong[] total;
    private readonly bool[] ok;

    public DiskSampler(int steadyCalls)
    {
        this.Stats = new SamplerStats(steadyCalls);
        var mask = GetLogicalDrives();
        var list = new List<string>();
        for (var i = 0; i < 26; i++)
        {
            if ((mask & (1u << i)) == 0)
            {
                continue;
            }

            var root = ((char)('A' + i)).ToString() + @":\";
            if (GetDriveTypeW(root) == DriveFixed)
            {
                list.Add(root);
            }
        }

        this.roots = [.. list];
        this.free = new ulong[this.roots.Length];
        this.total = new ulong[this.roots.Length];
        this.ok = new bool[this.roots.Length];
    }

    public string Name => "disk";

    public int PeriodSeconds => 30;

    public bool ExcludedFromAllocationGate => false;

    public SamplerStats Stats { get; }

    public void Sample(long nowTicks)
    {
        for (var i = 0; i < this.roots.Length; i++)
        {
            ulong avail;
            ulong totalBytes;
            ulong totalFree;
            this.ok[i] = GetDiskFreeSpaceExW(this.roots[i], &avail, &totalBytes, &totalFree);
            if (this.ok[i])
            {
                this.free[i] = avail;
                this.total[i] = totalBytes;
            }
        }
    }

    public void AppendValues(StringBuilder sb)
    {
        for (var i = 0; i < this.roots.Length; i++)
        {
            if (i > 0)
            {
                sb.Append("  ");
            }

            sb.Append(this.roots[i], 0, 2).Append(' ');
            if (!this.ok[i])
            {
                sb.Append("n/a");
                continue;
            }

            sb.Append((this.free[i] / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture)).Append('/')
              .Append((this.total[i] / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture)).Append("GB free");
        }

        if (this.roots.Length == 0)
        {
            sb.Append("(no fixed drives)");
        }
    }

    public void Dispose()
    {
    }
}
