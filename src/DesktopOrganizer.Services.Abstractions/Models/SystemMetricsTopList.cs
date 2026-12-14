namespace DesktopOrganizer.Services.Abstractions;

/// <summary>
/// A top-N list (descending by value) inside a <see cref="SystemMetricsSnapshot"/>. Names live in preallocated
/// char buffers, so filling or copying a list never allocates; <see cref="NameAt"/> materialises a
/// <see cref="string"/> lazily and reuses strings it has already created for the same text, so an unchanged
/// (or merely re-ordered) list costs nothing per refresh. Not thread-safe: one list belongs to one thread
/// at a time (the service's lock for its internal snapshot, the caller for its own).
/// </summary>
public sealed class SystemMetricsTopList
{
    /// <summary>Maximum stored name length; longer names are truncated.</summary>
    public const int MaxNameLength = 64;

    private const int StringPoolSize = 32;

    private readonly double[] _values;
    private readonly long[] _pids;
    private readonly char[][] _names;
    private readonly int[] _lengths;
    private readonly string?[] _strings;
    private readonly string?[] _pool = new string?[StringPoolSize];
    private int _poolNext;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMetricsTopList"/> class.
    /// </summary>
    /// <param name="capacity">Maximum number of entries.</param>
    public SystemMetricsTopList(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _values = new double[capacity];
        _pids = new long[capacity];
        _lengths = new int[capacity];
        _strings = new string?[capacity];
        _names = new char[capacity][];
        for (var i = 0; i < capacity; i++)
        {
            _names[i] = new char[MaxNameLength];
        }
    }

    /// <summary>Gets the number of entries.</summary>
    public int Count { get; private set; }

    /// <summary>Gets the maximum number of entries.</summary>
    public int Capacity => _values.Length;

    /// <summary>Gets the value of an entry: CPU/GPU share 0..1 of the machine, or RAM in bytes.</summary>
    /// <param name="index">Entry index in [0, <see cref="Count"/>).</param>
    /// <returns>The value.</returns>
    public double ValueAt(int index)
    {
        CheckIndex(index);
        return _values[index];
    }

    /// <summary>Gets the process identifier of an entry.</summary>
    /// <param name="index">Entry index in [0, <see cref="Count"/>).</param>
    /// <returns>The PID.</returns>
    public long PidAt(int index)
    {
        CheckIndex(index);
        return _pids[index];
    }

    /// <summary>Gets the name of an entry as a span (no allocation); valid until the next copy into this list.</summary>
    /// <param name="index">Entry index in [0, <see cref="Count"/>).</param>
    /// <returns>The name, empty when unknown.</returns>
    public ReadOnlySpan<char> NameSpanAt(int index)
    {
        CheckIndex(index);
        return _names[index].AsSpan(0, _lengths[index]);
    }

    /// <summary>Gets the name of an entry as a string, allocated only the first time this text is needed.</summary>
    /// <param name="index">Entry index in [0, <see cref="Count"/>).</param>
    /// <returns>The name, empty when unknown.</returns>
    public string NameAt(int index)
    {
        CheckIndex(index);
        var cached = _strings[index];
        if (cached is not null)
        {
            return cached;
        }

        var span = _names[index].AsSpan(0, _lengths[index]);
        if (span.IsEmpty)
        {
            return _strings[index] = string.Empty;
        }

        foreach (var known in _pool)
        {
            if (known is not null && span.SequenceEqual(known))
            {
                return _strings[index] = known;
            }
        }

        var created = new string(span);
        _pool[_poolNext] = created;
        _poolNext = (_poolNext + 1) % StringPoolSize;
        return _strings[index] = created;
    }

    /// <summary>Removes every entry.</summary>
    internal void Clear() => Count = 0;

    /// <summary>Appends an entry (ignored when the list is full); the name is copied and truncated.</summary>
    /// <param name="value">The value.</param>
    /// <param name="pid">The process identifier.</param>
    /// <param name="name">The process name.</param>
    internal void Add(double value, long pid, ReadOnlySpan<char> name)
    {
        if (Count >= _values.Length)
        {
            return;
        }

        Set(Count, value, pid, name);
        Count++;
    }

    /// <summary>Makes this list equal to <paramref name="source"/> without allocating.</summary>
    /// <param name="source">The list to copy.</param>
    internal void CopyFrom(SystemMetricsTopList source)
    {
        if (ReferenceEquals(source, this))
        {
            return;
        }

        Count = 0;
        var n = Math.Min(source.Count, _values.Length);
        for (var i = 0; i < n; i++)
        {
            Add(source._values[i], source._pids[i], source._names[i].AsSpan(0, source._lengths[i]));
        }
    }

    private void Set(int index, double value, long pid, ReadOnlySpan<char> name)
    {
        var length = Math.Min(name.Length, MaxNameLength);
        var text = name[..length];
        _values[index] = value;
        _pids[index] = pid;
        if (_lengths[index] != length || !text.SequenceEqual(_names[index].AsSpan(0, length)))
        {
            text.CopyTo(_names[index]);
            _lengths[index] = length;
            _strings[index] = null;
        }
    }

    private void CheckIndex(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
    }
}
