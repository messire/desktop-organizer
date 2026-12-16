using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using static SysmonProbe.NativeMethods;

namespace SysmonProbe.Samplers;

/// <summary>
/// ICMP echo every 5 s via IcmpSendEcho2 with an event handle (asynchronous, timeout 1000 ms). The completion is
/// observed through one <see cref="ThreadPool.RegisterWaitForSingleObject(WaitHandle, WaitOrTimerCallback, object?, int, bool)"/>
/// registration made at construction (recurring), so the sampling thread only issues the request (no allocation).
/// A new request is not issued while the previous one is still pending. The callback runs on the thread pool and is
/// excluded from the allocation gate by construction (per-thread counter).
/// </summary>
internal sealed unsafe class PingSampler : ISampler
{
    private const uint TimeoutMs = 1000;
    private const ushort PayloadSize = 32;
    private const uint ReplySize = 256;

    private readonly nint icmp;
    private readonly AutoResetEvent completed = new(false);
    private readonly RegisteredWaitHandle registration;
    private readonly uint destination;
    private readonly byte* payload;
    private readonly byte* reply;
    private int pending;
    private bool disposed;

    public PingSampler(int steadyCalls, string host)
    {
        this.Stats = new SamplerStats(steadyCalls);
        this.Host = host;
        this.destination = Resolve(host);
        this.payload = (byte*)NativeMemory.AllocZeroed(PayloadSize);
        this.reply = (byte*)NativeMemory.AllocZeroed(ReplySize);
        this.icmp = IcmpCreateFile();
        this.registration = ThreadPool.RegisterWaitForSingleObject(this.completed, this.OnCompleted, null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public string Name => "ping";

    public int PeriodSeconds => 5;

    public bool ExcludedFromAllocationGate => false;

    public SamplerStats Stats { get; }

    public string Host { get; }

    public int LastRoundTripMs { get; private set; } = -1;

    public long Sent { get; private set; }

    public long Replies { get; private set; }

    public long Timeouts { get; private set; }

    public long Skipped { get; private set; }

    public int LastError { get; private set; }

    public void Sample(long nowTicks)
    {
        if (this.icmp == 0 || this.icmp == -1 || this.destination == 0)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref this.pending, 1, 0) != 0)
        {
            this.Skipped++;
            return;
        }

        this.Sent++;
        var handle = this.completed.SafeWaitHandle.DangerousGetHandle();
        var result = IcmpSendEcho2(this.icmp, handle, 0, 0, this.destination, this.payload, PayloadSize, 0, this.reply, ReplySize, TimeoutMs);

        // Asynchronous mode (event handle): the event is signalled for every request that was accepted, so the
        // reply is consumed only by OnCompleted. Only a request rejected outright (0 and not ERROR_IO_PENDING)
        // never signals the event and has to release the pending flag here.
        if (result == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != ErrorIoPending)
            {
                this.LastError = error;
                Volatile.Write(ref this.pending, 0);
            }
        }
    }

    public void AppendValues(StringBuilder sb)
    {
        sb.Append("host=").Append(this.Host)
          .Append(" rtt=").Append(this.LastRoundTripMs < 0 ? "n/a" : this.LastRoundTripMs.ToString(CultureInfo.InvariantCulture) + "ms")
          .Append(" sent=").Append(this.Sent.ToString(CultureInfo.InvariantCulture))
          .Append(" replies=").Append(this.Replies.ToString(CultureInfo.InvariantCulture))
          .Append(" timeouts=").Append(this.Timeouts.ToString(CultureInfo.InvariantCulture))
          .Append(" skipped=").Append(this.Skipped.ToString(CultureInfo.InvariantCulture))
          .Append(" lastError=").Append(this.LastError.ToString(CultureInfo.InvariantCulture));
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;

        // The reply buffer must outlive an in-flight request: wait for its completion (≤ timeout + margin).
        var spins = 0;
        while (Volatile.Read(ref this.pending) != 0 && spins++ < 30)
        {
            Thread.Sleep(100);
        }

        using (var done = new ManualResetEvent(false))
        {
            if (this.registration.Unregister(done))
            {
                _ = done.WaitOne(2000);
            }
        }

        if (this.icmp != 0 && this.icmp != -1)
        {
            _ = IcmpCloseHandle(this.icmp);
        }

        this.completed.Dispose();
        if (Volatile.Read(ref this.pending) == 0)
        {
            NativeMemory.Free(this.reply);
        }

        NativeMemory.Free(this.payload);
    }

    private static uint Resolve(string host)
    {
        if (!IPAddress.TryParse(host, out var address))
        {
            address = null;
            foreach (var candidate in Dns.GetHostAddresses(host))
            {
                if (candidate.AddressFamily == AddressFamily.InterNetwork)
                {
                    address = candidate;
                    break;
                }
            }
        }

        if (address is null || address.AddressFamily != AddressFamily.InterNetwork)
        {
            return 0;
        }

        // IPAddr is the address in network byte order as laid out in memory.
        return MemoryMarshal.Read<uint>(address.GetAddressBytes());
    }

    private void OnCompleted(object? state, bool timedOut)
    {
        try
        {
            var count = IcmpParseReplies(this.reply, ReplySize);
            this.Consume(count);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Volatile.Write(ref this.pending, 0);
        }
    }

    private void Consume(uint replyCount)
    {
        var r = (IcmpEchoReply*)this.reply;
        if (replyCount > 0 && r->Status == 0)
        {
            this.Replies++;
            this.LastRoundTripMs = (int)r->RoundTripTime;
        }
        else
        {
            this.Timeouts++;
            this.LastRoundTripMs = -1;
        }

        Volatile.Write(ref this.pending, 0);
    }
}
