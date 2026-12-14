using System.Globalization;
using System.Text;

namespace SysmonProbe.Samplers;

/// <summary>
/// Fixed-size top-N selection without sorting the whole population and without allocation: candidates are
/// offered one by one and kept in a small descending array (insertion, O(N) per offer). After the pass the
/// owner copies the process names of the winners into preallocated char buffers (<see cref="SetName"/>), so
/// no <see cref="string"/> is materialised in the sampling loop.
/// </summary>
internal sealed class TopList
{
    private const int MaxNameLength = 64;

    private readonly double[] values;
    private readonly int[] tags;
    private readonly long[] pids;
    private readonly char[][] names;
    private readonly int[] nameLengths;

    public TopList(int size)
    {
        this.values = new double[size];
        this.tags = new int[size];
        this.pids = new long[size];
        this.nameLengths = new int[size];
        this.names = new char[size][];
        for (var i = 0; i < size; i++)
        {
            this.names[i] = new char[MaxNameLength];
        }
    }

    public int Count { get; private set; }

    public int Capacity => this.values.Length;

    public void Clear() => this.Count = 0;

    /// <summary>Offers a candidate. <paramref name="tag"/> is an owner-defined index (e.g. a process slot).</summary>
    public void Offer(double value, int tag, long pid)
    {
        var n = this.Count;
        if (n == this.values.Length && value <= this.values[n - 1])
        {
            return;
        }

        var pos = n < this.values.Length ? n : n - 1;
        while (pos > 0 && this.values[pos - 1] < value)
        {
            this.values[pos] = this.values[pos - 1];
            this.tags[pos] = this.tags[pos - 1];
            this.pids[pos] = this.pids[pos - 1];
            pos--;
        }

        this.values[pos] = value;
        this.tags[pos] = tag;
        this.pids[pos] = pid;
        if (n < this.values.Length)
        {
            this.Count = n + 1;
        }
    }

    public int TagAt(int index) => this.tags[index];

    public long PidAt(int index) => this.pids[index];

    public double ValueAt(int index) => this.values[index];

    public void SetName(int index, ReadOnlySpan<char> name)
    {
        var len = Math.Min(name.Length, MaxNameLength);
        name[..len].CopyTo(this.names[index]);
        this.nameLengths[index] = len;
    }

    /// <summary>Report time only.</summary>
    public void Append(StringBuilder sb, string unit, double scale, string format)
    {
        for (var i = 0; i < this.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            var name = this.nameLengths[i] == 0
                ? "pid" + this.pids[i].ToString(CultureInfo.InvariantCulture)
                : new string(this.names[i], 0, this.nameLengths[i]);
            sb.Append(name).Append('(').Append(this.pids[i].ToString(CultureInfo.InvariantCulture)).Append(")=")
              .Append((this.values[i] * scale).ToString(format, CultureInfo.InvariantCulture)).Append(unit);
        }

        if (this.Count == 0)
        {
            sb.Append("(empty)");
        }
    }
}
