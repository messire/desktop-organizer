using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace DesktopOrganizer.Services;

/// <summary>
/// WAN IP lookup for the system monitor (docs/PLANS/system-monitor-plan.md §1.1): one HTTPS GET of
/// <see cref="Endpoint"/> (plain-text body) every <see cref="RefreshInterval"/> while it is running, and nothing
/// at all otherwise. Runs as an async loop on the thread pool, never on the metrics sampling thread, so allocation
/// is fine here. The answer must parse as an IP address; any failure keeps the previous value (or none).
/// </summary>
/// <remarks>
/// A failed lookup is retried after <see cref="RetryInterval"/> instead of waiting a full refresh interval, so a
/// monitor started without a network shows the address soon after the network comes up (still at most one request
/// per two minutes). MANUAL VERIFY (Win10/Win11): offline start, proxy/captive-portal HTML answer, TLS interception.
/// </remarks>
internal sealed class WanIpProvider : IWanIpSource
{
    /// <summary>The lookup endpoint (HTTPS, plain-text answer).</summary>
    public const string Endpoint = "https://api.ipify.org";

    private const int MaxResponseLength = 64;

    private const int MaxResponseBufferBytes = 1024;

    private static readonly HttpClient Client = CreateClient();

    private readonly Func<CancellationToken, Task<string?>> _fetch;
    private readonly TimeSpan _refreshInterval;
    private readonly TimeSpan _retryInterval;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private string? _latest;

    /// <summary>
    /// Initializes a new instance of the <see cref="WanIpProvider"/> class that queries <see cref="Endpoint"/>.
    /// </summary>
    public WanIpProvider()
        : this(FetchAsync, RefreshInterval, RetryInterval)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="WanIpProvider"/> class with a custom lookup (tests).
    /// </summary>
    /// <param name="fetch">Returns a validated address, or <see langword="null"/> on failure.</param>
    /// <param name="refreshInterval">Delay after a successful lookup.</param>
    /// <param name="retryInterval">Delay after a failed lookup.</param>
    internal WanIpProvider(Func<CancellationToken, Task<string?>> fetch, TimeSpan refreshInterval, TimeSpan retryInterval)
    {
        ArgumentNullException.ThrowIfNull(fetch);
        _fetch = fetch;
        _refreshInterval = refreshInterval;
        _retryInterval = retryInterval;
    }

    /// <summary>Gets the delay between two successful lookups.</summary>
    public static TimeSpan RefreshInterval => TimeSpan.FromMinutes(15);

    /// <summary>Gets the delay before a failed lookup is repeated.</summary>
    public static TimeSpan RetryInterval => TimeSpan.FromMinutes(2);

    /// <summary>Gets the request timeout.</summary>
    public static TimeSpan RequestTimeout => TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public string? Latest => Volatile.Read(ref _latest);

    /// <summary>
    /// Validates a response body: trimmed, an IPv4 or IPv6 literal (never a bare number), returned in canonical form.
    /// </summary>
    /// <param name="text">The response body.</param>
    /// <param name="address">The canonical address text.</param>
    /// <returns><see langword="true"/> if <paramref name="text"/> is an IP address.</returns>
    public static bool TryParseAddress(string? text, out string address)
    {
        address = string.Empty;
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxResponseLength || trimmed.AsSpan().IndexOfAny('.', ':') < 0)
        {
            return false;
        }

        if (!IPAddress.TryParse(trimmed, out var ip)
            || (ip.AddressFamily != AddressFamily.InterNetwork && ip.AddressFamily != AddressFamily.InterNetworkV6))
        {
            return false;
        }

        address = ip.ToString();
        return true;
    }

    /// <inheritdoc />
    public void Start(Action onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        lock (_gate)
        {
            if (_cts is not null)
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _cts = cts;
            var token = cts.Token; // read now: Stop() may dispose the source before the task starts
            _ = Task.Run(() => RunAsync(onChanged, cts, token), CancellationToken.None);
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (_gate)
        {
            if (_cts is null)
            {
                return;
            }

            _cts.Cancel();
            _cts.Dispose();
            _cts = null;
            Volatile.Write(ref _latest, null);
        }
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    private static HttpClient CreateClient()
    {
        // The answer is one short address line: cap what may be buffered so a misbehaving endpoint (no or a false
        // Content-Length) cannot make the client read an arbitrarily large body.
        var client = new HttpClient { Timeout = RequestTimeout, MaxResponseContentBufferSize = MaxResponseBufferBytes };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopOrganizer");
        return client;
    }

    private static async Task<string?> FetchAsync(CancellationToken cancellationToken)
    {
        // ResponseContentRead (the default): the client buffers the body itself, which is where
        // MaxResponseContentBufferSize is enforced (an oversized body fails the request instead of being read).
        using var response = await Client.GetAsync(Endpoint, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxResponseLength)
        {
            return null;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return TryParseAddress(body, out var address) ? address : null;
    }

    private async Task RunAsync(Action onChanged, CancellationTokenSource source, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            string? address = null;
            try
            {
                address = await _fetch(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // Network, TLS, timeout, malformed answer: keep the previous value and try again later.
            }

            if (address is not null && Publish(source, address))
            {
                try
                {
                    onChanged();
                }
                catch (Exception)
                {
                    // A faulty callback must not stop the lookup.
                }
            }

            try
            {
                await Task.Delay(address is null ? _retryInterval : _refreshInterval, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private bool Publish(CancellationTokenSource source, string address)
    {
        lock (_gate)
        {
            // Stop() or a restart happened while the request was in flight: the answer belongs to nobody.
            if (!ReferenceEquals(_cts, source) || string.Equals(_latest, address, StringComparison.Ordinal))
            {
                return false;
            }

            Volatile.Write(ref _latest, address);
            return true;
        }
    }
}
