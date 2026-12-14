using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DesktopOrganizer.Services.Models.SystemMetrics;

namespace DesktopOrganizer.Services.Tools.SystemMetrics;

/// <summary>
/// ICMP echo every <see cref="Period"/> through <see cref="ISystemMetricsApi.IcmpSendEcho2"/> in asynchronous
/// (event) mode with a <see cref="TimeoutMs"/> timeout. The sampling thread only issues the request; the reply is
/// consumed exclusively by one recurring <see cref="ThreadPool.RegisterWaitForSingleObject(WaitHandle, WaitOrTimerCallback, object?, int, bool)"/>
/// callback registered at construction, so the request path allocates nothing. No new request is issued while the
/// previous one is in flight (the reply buffer is shared). The callback runs on the thread pool, does minimal work
/// inside try/catch/finally and always releases the in-flight flag.
/// </summary>
/// <remarks>
/// The sampling thread never blocks on DNS: an IPv4 literal is parsed in place; a host name starts one
/// <see cref="Dns.GetHostAddressesAsync(string, AddressFamily, CancellationToken)"/> lookup (at most one in flight, a
/// failed one is retried after <see cref="ResolveRetryInterval"/>), whose continuation publishes the address with
/// <see cref="Volatile.Write(ref uint, uint)"/>; <see cref="Sample"/> only reads it and skips the pass until it is
/// there. <see cref="Latest"/> is written by the callback thread and read by the service thread under a private lock.
/// <see cref="Dispose"/> may block up to ~3 s while a request is in flight — call it from the service thread, not the
/// UI thread; at application shutdown <see cref="DisposeWithoutWaiting"/> is used instead.
/// MANUAL VERIFY (Win10/Win11): host unreachable / no network (expect <see cref="PingStatus.NoReply"/>), host name
/// instead of an IP literal, firewall blocking ICMP.
/// </remarks>
internal sealed unsafe class PingSampler : ISystemMetricsSampler
{
    /// <summary>Echo timeout in milliseconds.</summary>
    public const uint TimeoutMs = 1000;

    private const ushort PayloadSize = 32;
    private const uint ReplySize = 256;
    private const int ErrorIoPending = 997;

    private readonly ISystemMetricsApi _api;
    private readonly object _latestLock = new();
    private readonly AutoResetEvent _completed = new(false);
    private readonly RegisteredWaitHandle _registration;
    private readonly nint _icmp;
    private readonly byte* _payload;
    private readonly byte* _reply;
    private uint _destination;
    private int _resolveInFlight;
    private bool _resolveAttempted;
    private long _nextResolveTimestamp;
    private int _pending;
    private long _sentTimestamp;
    private PingReading _latest = new(PingStatus.Unknown, -1);
    private long _replies;
    private long _noReplies;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="PingSampler"/> class. Does not touch DNS.
    /// </summary>
    /// <param name="api">Native layer.</param>
    /// <param name="host">IPv4 literal or host name to ping.</param>
    public PingSampler(ISystemMetricsApi api, string host)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        _api = api;
        Host = host;
        _payload = (byte*)NativeMemory.AllocZeroed(PayloadSize);
        _reply = (byte*)NativeMemory.AllocZeroed(ReplySize);
        _icmp = api.IcmpCreateFile();
        _registration = ThreadPool.RegisterWaitForSingleObject(_completed, OnCompleted, null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Gets the delay before a failed host resolution is retried.</summary>
    public static TimeSpan ResolveRetryInterval => TimeSpan.FromSeconds(60);

    /// <summary>Gets the age after which an unsignalled request is abandoned.</summary>
    public static TimeSpan StuckRequestTimeout => TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    public TimeSpan Period => TimeSpan.FromSeconds(5);

    /// <summary>Gets the configured host.</summary>
    public string Host { get; }

    /// <summary>Gets the latest completed result (thread-safe).</summary>
    public PingReading Latest
    {
        get
        {
            lock (_latestLock)
            {
                return _latest;
            }
        }
    }

    /// <summary>Gets a value indicating whether a request is in flight.</summary>
    public bool IsPending => Volatile.Read(ref _pending) != 0;

    /// <summary>Gets the number of requests issued (diagnostics).</summary>
    public long Sent { get; private set; }

    /// <summary>Gets the number of passes skipped because the previous request was still in flight (diagnostics).</summary>
    public long Skipped { get; private set; }

    /// <summary>Gets the number of replies received (diagnostics).</summary>
    public long Replies => Interlocked.Read(ref _replies);

    /// <summary>Gets the number of timed-out or failed requests (diagnostics).</summary>
    public long NoReplies => Interlocked.Read(ref _noReplies);

    /// <summary>Gets the Win32 error of the latest rejected request (diagnostics).</summary>
    public int LastError { get; private set; }

    /// <inheritdoc />
    public void Sample(long timestamp)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_icmp == 0 || _icmp == -1)
        {
            return;
        }

        var destination = Volatile.Read(ref _destination);
        if (destination == 0)
        {
            StartResolve(timestamp);
            destination = Volatile.Read(ref _destination);
            if (destination == 0)
            {
                return;
            }
        }

        if (Interlocked.CompareExchange(ref _pending, 1, 0) != 0)
        {
            Skipped++;
            if (timestamp - _sentTimestamp > (long)(StuckRequestTimeout.TotalSeconds * Stopwatch.Frequency))
            {
                // The event was never signalled (should not happen in event mode): long past the echo timeout
                // the kernel no longer touches the reply buffer, so recover instead of pinging never again.
                Publish(new PingReading(PingStatus.NoReply, -1));
                Volatile.Write(ref _pending, 0);
            }

            return;
        }

        Sent++;
        _sentTimestamp = timestamp;
        var result = _api.IcmpSendEcho2(_icmp, _completed, destination, (nint)_payload, PayloadSize, (nint)_reply, ReplySize, TimeoutMs, out var error);

        // Asynchronous mode: every accepted request signals the event, so its reply is consumed only by
        // OnCompleted. A request rejected outright (0 and not ERROR_IO_PENDING) never signals the event and
        // releases the in-flight flag here.
        if (result == 0 && error != ErrorIoPending)
        {
            LastError = error;
            Publish(new PingReading(PingStatus.NoReply, -1));
            Interlocked.Increment(ref _noReplies);
            Volatile.Write(ref _pending, 0);
        }
    }

    /// <inheritdoc />
    public void Dispose() => Release(waitForInFlight: true);

    /// <summary>
    /// Application-shutdown variant of <see cref="Dispose"/>: never waits. A request still in flight keeps its reply
    /// buffer and completion event alive — deliberately leaked (a few hundred bytes and one event handle, reclaimed
    /// by the OS when the process exits a moment later) rather than freed under the kernel's feet.
    /// </summary>
    public void DisposeWithoutWaiting() => Release(waitForInFlight: false);

    private static bool TryParseIpv4(IPAddress? address, out uint destination)
    {
        destination = 0;
        if (address is null || address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        // IPAddr is the address in network byte order as laid out in memory.
        Span<byte> bytes = stackalloc byte[4];
        if (!address.TryWriteBytes(bytes, out var written) || written != 4)
        {
            return false;
        }

        destination = MemoryMarshal.Read<uint>(bytes);
        return destination != 0;
    }

    private static uint FirstIpv4(IPAddress[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (TryParseIpv4(candidate, out var destination))
            {
                return destination;
            }
        }

        return 0;
    }

    private void Release(bool waitForInFlight)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (waitForInFlight)
        {
            // The reply buffer and the event must outlive an in-flight request: wait for its completion
            // (≤ timeout + margin).
            var spins = 0;
            while (Volatile.Read(ref _pending) != 0 && spins++ < 30)
            {
                Thread.Sleep(100);
            }

            using var done = new ManualResetEvent(false);
            if (_registration.Unregister(done))
            {
                _ = done.WaitOne(2000);
            }
        }
        else
        {
            // No wait for callbacks already running: they only touch the reply buffer while a request is pending,
            // and then the buffer is leaked below.
            _ = _registration.Unregister(null);
        }

        if (_icmp != 0 && _icmp != -1)
        {
            _ = _api.IcmpCloseHandle(_icmp);
        }

        // Still in flight after the wait (should not happen): leak the event and the reply buffer rather than
        // let the kernel write into freed memory or signal a recycled handle.
        if (Volatile.Read(ref _pending) == 0)
        {
            _completed.Dispose();
            NativeMemory.Free(_reply);
        }

        NativeMemory.Free(_payload);
    }

    // Sampling thread only. Never blocks: a literal is parsed in place, a name starts one asynchronous lookup.
    private void StartResolve(long timestamp)
    {
        if (Volatile.Read(ref _resolveInFlight) != 0 || (_resolveAttempted && timestamp < _nextResolveTimestamp))
        {
            return;
        }

        _resolveAttempted = true;
        _nextResolveTimestamp = timestamp + (long)(ResolveRetryInterval.TotalSeconds * Stopwatch.Frequency);
        if (IPAddress.TryParse(Host, out var literal))
        {
            // An IPv6 or otherwise unusable literal stays unresolved (retried on the same gate, harmlessly).
            if (TryParseIpv4(literal, out var parsed))
            {
                Volatile.Write(ref _destination, parsed);
            }

            return;
        }

        Task<IPAddress[]> lookup;
        try
        {
            lookup = Dns.GetHostAddressesAsync(Host, AddressFamily.InterNetwork);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            // Invalid name: stay Unknown and retry after the gate.
            return;
        }

        Volatile.Write(ref _resolveInFlight, 1);
        _ = lookup.ContinueWith(
            static (task, state) => ((PingSampler)state!).OnResolved(task),
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    // Thread-pool continuation of the lookup: publishes the address (or nothing) and frees the in-flight gate.
    private void OnResolved(Task<IPAddress[]> lookup)
    {
        try
        {
            if (lookup.IsCompletedSuccessfully && FirstIpv4(lookup.Result) is var destination and not 0)
            {
                Volatile.Write(ref _destination, destination);
            }
            else
            {
                // Observe a fault (unresolvable host) so it is not reported as unobserved; retried after the gate.
                _ = lookup.Exception;
            }
        }
        finally
        {
            Volatile.Write(ref _resolveInFlight, 0);
        }
    }

    private void Publish(PingReading reading)
    {
        lock (_latestLock)
        {
            _latest = reading;
        }
    }

    private void OnCompleted(object? state, bool timedOut)
    {
        // Thread-pool callback: minimal work, never throws, always releases the in-flight flag.
        if (Volatile.Read(ref _pending) == 0)
        {
            return;
        }

        try
        {
            var count = _api.IcmpParseReplies((nint)_reply, ReplySize);
            var r = (IcmpEchoReply*)_reply;
            if (count > 0 && r->Status == IcmpEchoReply.StatusSuccess)
            {
                Publish(new PingReading(PingStatus.Reply, (int)Math.Min(r->RoundTripTime, int.MaxValue)));
                Interlocked.Increment(ref _replies);
            }
            else
            {
                Publish(new PingReading(PingStatus.NoReply, -1));
                Interlocked.Increment(ref _noReplies);
            }
        }
        catch (Exception)
        {
            Publish(new PingReading(PingStatus.NoReply, -1));
        }
        finally
        {
            Volatile.Write(ref _pending, 0);
        }
    }
}
