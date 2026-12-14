namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// Maps a process identity (PID, CreateTime) to a stable slot index in [0, <see cref="Capacity"/>) with an
/// open-addressing (linear probing) table. A reused PID with a new CreateTime is a new key, so per-process
/// deltas never "jump". Fixed capacity, no allocation after construction: slots of processes that were not seen
/// during a pass are freed at <see cref="EndPass"/> and the bucket array is rebuilt in place.
/// </summary>
internal sealed class ProcessKeyMap
{
    private readonly int[] _buckets;
    private readonly int _mask;
    private readonly long[] _pids;
    private readonly long[] _createTimes;
    private readonly int[] _seenPass;
    private readonly bool[] _live;
    private readonly int[] _freeStack;
    private int _freeCount;
    private int _pass;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessKeyMap"/> class.
    /// </summary>
    /// <param name="capacity">Maximum number of tracked processes.</param>
    public ProcessKeyMap(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        Capacity = capacity;
        var bucketCount = 1;
        while (bucketCount < capacity * 2)
        {
            bucketCount <<= 1;
        }

        _buckets = new int[bucketCount];
        _mask = bucketCount - 1;
        _pids = new long[capacity];
        _createTimes = new long[capacity];
        _seenPass = new int[capacity];
        _live = new bool[capacity];
        _freeStack = new int[capacity];
        Clear();
    }

    /// <summary>Gets the maximum number of tracked processes.</summary>
    public int Capacity { get; }

    /// <summary>Gets the number of live slots.</summary>
    public int Count => Capacity - _freeCount;

    /// <summary>Gets the number of processes that did not fit (table full) since construction.</summary>
    public long Overflow { get; private set; }

    /// <summary>Frees every slot (used when the sampler drops its state after a failed query).</summary>
    public void Clear()
    {
        for (var i = 0; i < Capacity; i++)
        {
            _freeStack[i] = Capacity - 1 - i;
            _live[i] = false;
        }

        _freeCount = Capacity;
        Array.Fill(_buckets, -1);
    }

    /// <summary>Starts a pass over a new process snapshot.</summary>
    public void BeginPass() => _pass++;

    /// <summary>Returns the slot for the key (marking it seen in this pass), or -1 when the table is full.</summary>
    /// <param name="pid">Process identifier.</param>
    /// <param name="createTime">Process creation time.</param>
    /// <param name="added"><see langword="true"/> when the key was not tracked before this call.</param>
    public int GetOrAdd(long pid, long createTime, out bool added)
    {
        var b = Hash(pid, createTime) & _mask;
        while (true)
        {
            var slot = _buckets[b];
            if (slot < 0)
            {
                break;
            }

            if (_pids[slot] == pid && _createTimes[slot] == createTime)
            {
                _seenPass[slot] = _pass;
                added = false;
                return slot;
            }

            b = (b + 1) & _mask;
        }

        added = true;
        if (_freeCount == 0)
        {
            Overflow++;
            return -1;
        }

        var newSlot = _freeStack[--_freeCount];
        _pids[newSlot] = pid;
        _createTimes[newSlot] = createTime;
        _seenPass[newSlot] = _pass;
        _live[newSlot] = true;
        _buckets[b] = newSlot;
        return newSlot;
    }

    /// <summary>Frees every slot not seen since <see cref="BeginPass"/>; rebuilds the buckets if anything was freed.</summary>
    public void EndPass()
    {
        var removed = 0;
        for (var slot = 0; slot < Capacity; slot++)
        {
            if (_live[slot] && _seenPass[slot] != _pass)
            {
                _live[slot] = false;
                _freeStack[_freeCount++] = slot;
                removed++;
            }
        }

        if (removed == 0)
        {
            return;
        }

        Array.Fill(_buckets, -1);
        for (var slot = 0; slot < Capacity; slot++)
        {
            if (!_live[slot])
            {
                continue;
            }

            var b = Hash(_pids[slot], _createTimes[slot]) & _mask;
            while (_buckets[b] >= 0)
            {
                b = (b + 1) & _mask;
            }

            _buckets[b] = slot;
        }
    }

    /// <summary>Gets the PID that owns a live slot.</summary>
    /// <param name="slot">Slot index.</param>
    public long PidOf(int slot) => _pids[slot];

    private static int Hash(long pid, long createTime)
    {
        var h = unchecked(((ulong)pid * 0x9E3779B97F4A7C15UL) ^ ((ulong)createTime * 0xC2B2AE3D27D4EB4FUL));
        return (int)(h ^ (h >> 29));
    }
}
