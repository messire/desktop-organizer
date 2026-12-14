namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// Fixed-size top-N selection without sorting the population and without allocation: candidates are offered
/// one by one and kept in a small descending array (insertion, O(N) per offer). Equal values keep offer order
/// (a later equal candidate never displaces an earlier one). After the pass the owner copies the winners'
/// names into the preallocated char buffers with <see cref="SetName"/>, so no <see cref="string"/> is created
/// while sampling; consumers read them as spans (<see cref="NameAt"/>).
/// </summary>
internal sealed class TopList
{
    /// <summary>Maximum stored name length; longer names are truncated.</summary>
    public const int MaxNameLength = 64;

    private readonly double[] _values;
    private readonly int[] _tags;
    private readonly long[] _pids;
    private readonly char[][] _names;
    private readonly int[] _nameLengths;

    /// <summary>
    /// Initializes a new instance of the <see cref="TopList"/> class.
    /// </summary>
    /// <param name="capacity">Number of entries kept (N).</param>
    public TopList(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _values = new double[capacity];
        _tags = new int[capacity];
        _pids = new long[capacity];
        _nameLengths = new int[capacity];
        _names = new char[capacity][];
        for (var i = 0; i < capacity; i++)
        {
            _names[i] = new char[MaxNameLength];
        }
    }

    /// <summary>Gets the number of entries, at most <see cref="Capacity"/>; entries are in descending value order.</summary>
    public int Count { get; private set; }

    /// <summary>Gets the maximum number of entries.</summary>
    public int Capacity => _values.Length;

    /// <summary>Removes every entry.</summary>
    public void Clear() => Count = 0;

    /// <summary>Offers a candidate.</summary>
    /// <param name="value">Ranking value (higher wins).</param>
    /// <param name="tag">Owner-defined index (for example a process slot), -1 for none.</param>
    /// <param name="pid">Process identifier.</param>
    public void Offer(double value, int tag, long pid)
    {
        var n = Count;
        if (n == _values.Length && value <= _values[n - 1])
        {
            return;
        }

        // The name buffer of the slot being overwritten (a free slot or the evicted last entry) is recycled
        // for the new candidate; names move with their entries, so no allocation and no stale pairing.
        var pos = n < _values.Length ? n : n - 1;
        var spare = _names[pos];
        while (pos > 0 && _values[pos - 1] < value)
        {
            _values[pos] = _values[pos - 1];
            _tags[pos] = _tags[pos - 1];
            _pids[pos] = _pids[pos - 1];
            _names[pos] = _names[pos - 1];
            _nameLengths[pos] = _nameLengths[pos - 1];
            pos--;
        }

        _values[pos] = value;
        _tags[pos] = tag;
        _pids[pos] = pid;
        _names[pos] = spare;
        _nameLengths[pos] = 0;
        if (n < _values.Length)
        {
            Count = n + 1;
        }
    }

    /// <summary>Gets the owner tag of an entry.</summary>
    /// <param name="index">Entry index in [0, <see cref="Count"/>).</param>
    public int TagAt(int index) => _tags[index];

    /// <summary>Gets the process identifier of an entry.</summary>
    /// <param name="index">Entry index in [0, <see cref="Count"/>).</param>
    public long PidAt(int index) => _pids[index];

    /// <summary>Gets the ranking value of an entry.</summary>
    /// <param name="index">Entry index in [0, <see cref="Count"/>).</param>
    public double ValueAt(int index) => _values[index];

    /// <summary>Gets the name of an entry (empty when unknown); valid until the next sample.</summary>
    /// <param name="index">Entry index in [0, <see cref="Count"/>).</param>
    public ReadOnlySpan<char> NameAt(int index) => _names[index].AsSpan(0, _nameLengths[index]);

    /// <summary>Copies (and truncates to <see cref="MaxNameLength"/>) the name of an entry.</summary>
    /// <param name="index">Entry index in [0, <see cref="Count"/>).</param>
    /// <param name="name">The name; empty for unknown.</param>
    public void SetName(int index, ReadOnlySpan<char> name)
    {
        var len = Math.Min(name.Length, MaxNameLength);
        name[..len].CopyTo(_names[index]);
        _nameLengths[index] = len;
    }
}
