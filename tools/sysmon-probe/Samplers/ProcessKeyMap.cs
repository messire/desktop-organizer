namespace SysmonProbe.Samplers;

/// <summary>
/// Maps a process identity (PID, CreateTime) to a stable slot index in [0, <see cref="Capacity"/>) with an
/// open-addressing (linear probing) table. A reused PID with a new CreateTime is a new key, so per-process
/// deltas never "jump". Fixed capacity, no allocation after construction: slots of processes that were not
/// seen during a pass are freed at <see cref="EndPass"/> and the bucket array is rebuilt in place.
/// Every allocation of a slot gets a new <see cref="Stamp"/>, so dependants can detect slot reuse.
/// </summary>
internal sealed class ProcessKeyMap
{
    private readonly int[] buckets;
    private readonly int mask;
    private readonly long[] pids;
    private readonly long[] createTimes;
    private readonly int[] seenPass;
    private readonly bool[] live;
    private readonly long[] stamps;
    private readonly int[] freeStack;
    private int freeCount;
    private int pass;
    private long nextStamp;

    public ProcessKeyMap(int capacity)
    {
        this.Capacity = capacity;
        var bucketCount = 1;
        while (bucketCount < capacity * 2)
        {
            bucketCount <<= 1;
        }

        this.buckets = new int[bucketCount];
        this.mask = bucketCount - 1;
        this.pids = new long[capacity];
        this.createTimes = new long[capacity];
        this.seenPass = new int[capacity];
        this.live = new bool[capacity];
        this.stamps = new long[capacity];
        this.freeStack = new int[capacity];
        for (var i = 0; i < capacity; i++)
        {
            this.freeStack[i] = capacity - 1 - i;
        }

        this.freeCount = capacity;
        Array.Fill(this.buckets, -1);
    }

    public int Capacity { get; }

    public int Count => this.Capacity - this.freeCount;

    /// <summary>Gets the number of processes that did not fit (table full) since construction.</summary>
    public long Overflow { get; private set; }

    public void BeginPass() => this.pass++;

    /// <summary>Returns the slot for the key (marking it seen in this pass) or -1 if the table is full.</summary>
    public int GetOrAdd(long pid, long createTime, out bool added)
    {
        var b = Hash(pid, createTime) & this.mask;
        while (true)
        {
            var slot = this.buckets[b];
            if (slot < 0)
            {
                break;
            }

            if (this.pids[slot] == pid && this.createTimes[slot] == createTime)
            {
                this.seenPass[slot] = this.pass;
                added = false;
                return slot;
            }

            b = (b + 1) & this.mask;
        }

        added = true;
        if (this.freeCount == 0)
        {
            this.Overflow++;
            return -1;
        }

        var newSlot = this.freeStack[--this.freeCount];
        this.pids[newSlot] = pid;
        this.createTimes[newSlot] = createTime;
        this.seenPass[newSlot] = this.pass;
        this.live[newSlot] = true;
        this.stamps[newSlot] = ++this.nextStamp;
        this.buckets[b] = newSlot;
        return newSlot;
    }

    /// <summary>Frees every slot not seen since <see cref="BeginPass"/>; rebuilds the buckets if anything was freed.</summary>
    public void EndPass()
    {
        var removed = 0;
        for (var slot = 0; slot < this.Capacity; slot++)
        {
            if (this.live[slot] && this.seenPass[slot] != this.pass)
            {
                this.live[slot] = false;
                this.freeStack[this.freeCount++] = slot;
                removed++;
            }
        }

        if (removed == 0)
        {
            return;
        }

        Array.Fill(this.buckets, -1);
        for (var slot = 0; slot < this.Capacity; slot++)
        {
            if (!this.live[slot])
            {
                continue;
            }

            var b = Hash(this.pids[slot], this.createTimes[slot]) & this.mask;
            while (this.buckets[b] >= 0)
            {
                b = (b + 1) & this.mask;
            }

            this.buckets[b] = slot;
        }
    }

    public bool IsLive(int slot) => this.live[slot];

    public long Stamp(int slot) => this.stamps[slot];

    public long PidOf(int slot) => this.pids[slot];

    /// <summary>Gets the CreateTime (FILETIME, 100 ns) of the process instance that owns the slot.</summary>
    public long CreateTimeOf(int slot) => this.createTimes[slot];

    private static int Hash(long pid, long createTime)
    {
        var h = unchecked(((ulong)pid * 0x9E3779B97F4A7C15UL) ^ ((ulong)createTime * 0xC2B2AE3D27D4EB4FUL));
        return (int)(h ^ (h >> 29));
    }
}
