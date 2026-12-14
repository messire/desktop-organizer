using System.Diagnostics;
using System.Globalization;
using System.Text;
using static SysmonProbe.NativeMethods;

namespace SysmonProbe.Samplers;

/// <summary>
/// Network throughput: GetIfTable2 every 60 s selects active interfaces (oper status Up, hardware interface,
/// not a filter/loopback), then GetIfEntry2 every second reads only those rows into a stack-allocated MIB_IF_ROW2.
/// Counter wrap/reset (new &lt; old) yields a zero delta for that tick.
/// </summary>
internal sealed unsafe class NetSampler : ISampler
{
    private const int MaxInterfaces = 8;
    private const int RescanSeconds = 60;
    private const byte HardwareInterfaceFlag = 0x01;
    private const byte FilterInterfaceFlag = 0x02;

    private readonly ulong[] luids = new ulong[MaxInterfaces];
    private readonly ulong[] lastIn = new ulong[MaxInterfaces];
    private readonly ulong[] lastOut = new ulong[MaxInterfaces];
    private readonly bool[] primed = new bool[MaxInterfaces];
    private int interfaceCount;
    private long nextRescanTicks;
    private long lastTicks;

    public NetSampler(int steadyCalls) => this.Stats = new SamplerStats(steadyCalls);

    public string Name => "net";

    public int PeriodSeconds => 1;

    public bool ExcludedFromAllocationGate => false;

    public SamplerStats Stats { get; }

    public double DownBytesPerSecond { get; private set; }

    public double UpBytesPerSecond { get; private set; }

    public int Rescans { get; private set; }

    public int EntryFailures { get; private set; }

    public void Sample(long nowTicks)
    {
        if (nowTicks >= this.nextRescanTicks)
        {
            this.Rescan();
            this.nextRescanTicks = nowTicks + (RescanSeconds * Stopwatch.Frequency);
        }

        var seconds = this.lastTicks == 0 ? 0 : (double)(nowTicks - this.lastTicks) / Stopwatch.Frequency;
        this.lastTicks = nowTicks;
        ulong down = 0;
        ulong up = 0;
        MibIfRow2 row;
        for (var i = 0; i < this.interfaceCount; i++)
        {
            row = default;
            row.InterfaceLuid = this.luids[i];
            if (GetIfEntry2(&row) != ErrorSuccess)
            {
                this.EntryFailures++;
                this.primed[i] = false;
                continue;
            }

            if (this.primed[i])
            {
                down += row.InOctets >= this.lastIn[i] ? row.InOctets - this.lastIn[i] : 0;
                up += row.OutOctets >= this.lastOut[i] ? row.OutOctets - this.lastOut[i] : 0;
            }

            this.lastIn[i] = row.InOctets;
            this.lastOut[i] = row.OutOctets;
            this.primed[i] = true;
        }

        if (seconds > 0)
        {
            this.DownBytesPerSecond = down / seconds;
            this.UpBytesPerSecond = up / seconds;
        }
    }

    public void AppendValues(StringBuilder sb)
    {
        sb.Append("interfaces=").Append(this.interfaceCount.ToString(CultureInfo.InvariantCulture))
          .Append(" down=").Append((this.DownBytesPerSecond / 1024).ToString("0.0", CultureInfo.InvariantCulture)).Append("KB/s")
          .Append(" up=").Append((this.UpBytesPerSecond / 1024).ToString("0.0", CultureInfo.InvariantCulture)).Append("KB/s")
          .Append(" rescans=").Append(this.Rescans.ToString(CultureInfo.InvariantCulture))
          .Append(" entryFail=").Append(this.EntryFailures.ToString(CultureInfo.InvariantCulture));
    }

    public void Dispose()
    {
    }

    private void Rescan()
    {
        this.Rescans++;
        void* table = null;
        if (GetIfTable2(&table) != ErrorSuccess || table == null)
        {
            return;
        }

        try
        {
            var count = *(uint*)table;
            var rows = (MibIfRow2*)((byte*)table + 8); // MIB_IF_TABLE2: ULONG NumEntries; (pad) MIB_IF_ROW2 Table[];
            Span<ulong> newLuids = stackalloc ulong[MaxInterfaces];
            Span<ulong> newIn = stackalloc ulong[MaxInterfaces];
            Span<ulong> newOut = stackalloc ulong[MaxInterfaces];
            Span<bool> newPrimed = stackalloc bool[MaxInterfaces];
            var n = 0;
            for (var i = 0; i < count && n < MaxInterfaces; i++)
            {
                var r = rows + i;
                if (r->OperStatus != IfOperStatusUp || r->Type == IfTypeSoftwareLoopback)
                {
                    continue;
                }

                if ((r->InterfaceAndOperStatusFlags & HardwareInterfaceFlag) == 0 || (r->InterfaceAndOperStatusFlags & FilterInterfaceFlag) != 0)
                {
                    continue;
                }

                var prev = this.IndexOf(r->InterfaceLuid);
                newLuids[n] = r->InterfaceLuid;
                newIn[n] = prev >= 0 ? this.lastIn[prev] : 0;
                newOut[n] = prev >= 0 ? this.lastOut[prev] : 0;
                newPrimed[n] = prev >= 0 && this.primed[prev]; // keep deltas continuous across rescans
                n++;
            }

            for (var k = 0; k < n; k++)
            {
                this.luids[k] = newLuids[k];
                this.lastIn[k] = newIn[k];
                this.lastOut[k] = newOut[k];
                this.primed[k] = newPrimed[k];
            }

            this.interfaceCount = n;
        }
        finally
        {
            FreeMibTable(table);
        }
    }

    private int IndexOf(ulong luid)
    {
        for (var k = 0; k < this.interfaceCount; k++)
        {
            if (this.luids[k] == luid)
            {
                return k;
            }
        }

        return -1;
    }
}
