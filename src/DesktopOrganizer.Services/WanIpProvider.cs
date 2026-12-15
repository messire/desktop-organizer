using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.Services;

/// <summary>
/// WAN IP lookup for the system monitor (docs/PLANS/system-monitor-plan.md §1.1): one HTTPS GET of
/// <see cref="Endpoint"/> (a small JSON object with the address and its approximate coordinates, for the map's
/// "you are here" dot) every <see cref="RefreshInterval"/> while it is running, and nothing at all otherwise. Runs as an async loop on the thread pool, never on the metrics sampling thread, so allocation
/// is fine here. The answer must parse as an IP address; any failure keeps the previous value (or none).
/// </summary>
/// <remarks>
/// A failed lookup is retried after <see cref="RetryInterval"/> instead of waiting a full refresh interval, so a
/// monitor started without a network shows the address soon after the network comes up (still at most one request
/// per two minutes). MANUAL VERIFY (Win10/Win11): offline start, proxy/captive-portal HTML answer, TLS interception.
/// </remarks>
internal sealed class WanIpProvider : IWanIpSource
{
    /// <summary>The lookup endpoint (HTTPS, JSON answer with <c>ip</c>, <c>latitude</c>, <c>longitude</c>; free, no key).</summary>
    public const string Endpoint = "https://get.geojs.io/v1/ip/geo.json";

    private const int MaxResponseLength = 64;

    private const int MaxResponseBufferBytes = 8 * 1024;

    private static readonly HttpClient Client = CreateClient();

    private readonly Func<CancellationToken, Task<WanLookup?>> _fetch;
    private readonly TimeSpan _refreshInterval;
    private readonly TimeSpan _retryInterval;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private WanLookup? _latest;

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
        : this(WithoutLocation(fetch), refreshInterval, retryInterval)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="WanIpProvider"/> class with a custom lookup that also reports a position (tests).
    /// </summary>
    /// <param name="fetch">Returns a validated answer, or <see langword="null"/> on failure.</param>
    /// <param name="refreshInterval">Delay after a successful lookup.</param>
    /// <param name="retryInterval">Delay after a failed lookup.</param>
    internal WanIpProvider(Func<CancellationToken, Task<WanLookup?>> fetch, TimeSpan refreshInterval, TimeSpan retryInterval)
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
    public string? Latest => Volatile.Read(ref _latest)?.Address;

    /// <inheritdoc />
    public GeoPoint? Location => Volatile.Read(ref _latest)?.Location;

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

    /// <summary>
    /// Parses the endpoint's JSON answer: <c>ip</c> must be an IP address (see <see cref="TryParseAddress"/>);
    /// <c>latitude</c>/<c>longitude</c> (numbers or numeric strings) are optional and dropped unless both are valid.
    /// </summary>
    /// <param name="json">The response body.</param>
    /// <returns>The answer, or <see langword="null"/> when the body is not a usable answer.</returns>
    public static WanLookup? TryParseLookup(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("ip", out var ip)
                || ip.ValueKind != JsonValueKind.String
                || !TryParseAddress(ip.GetString(), out var address))
            {
                return null;
            }

            GeoPoint? location = null;
            if (TryReadDegrees(root, "latitude", out var latitude)
                && TryReadDegrees(root, "longitude", out var longitude)
                && GeoPoint.IsValid(latitude, longitude))
            {
                location = new GeoPoint(latitude, longitude);
            }

            return new WanLookup(address, location);
        }
        catch (JsonException)
        {
            return null;
        }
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

    private static async Task<WanLookup?> FetchAsync(CancellationToken cancellationToken)
    {
        // ResponseContentRead (the default): the client buffers the body itself, which is where
        // MaxResponseContentBufferSize is enforced (an oversized body fails the request instead of being read).
        using var response = await Client.GetAsync(Endpoint, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxResponseBufferBytes)
        {
            return null;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return TryParseLookup(body);
    }

    private static Func<CancellationToken, Task<WanLookup?>> WithoutLocation(Func<CancellationToken, Task<string?>> fetch)
    {
        ArgumentNullException.ThrowIfNull(fetch);
        return async token => await fetch(token).ConfigureAwait(false) is { } address ? new WanLookup(address, null) : null;
    }

    private static bool TryReadDegrees(JsonElement root, string name, out double value)
    {
        value = 0;
        if (!root.TryGetProperty(name, out var element))
        {
            return false;
        }

        return element.ValueKind switch
        {
            JsonValueKind.Number => element.TryGetDouble(out value),
            JsonValueKind.String => double.TryParse(element.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value),
            _ => false,
        };
    }

    private async Task RunAsync(Action onChanged, CancellationTokenSource source, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            WanLookup? address = null;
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

    private bool Publish(CancellationTokenSource source, WanLookup address)
    {
        lock (_gate)
        {
            // Stop() or a restart happened while the request was in flight: the answer belongs to nobody.
            if (!ReferenceEquals(_cts, source) || Equals(_latest, address))
            {
                return false;
            }

            Volatile.Write(ref _latest, address);
            return true;
        }
    }
}

/// <summary>One answer of the WAN lookup.</summary>
/// <param name="Address">The validated address text.</param>
/// <param name="Location">Its approximate position, or <see langword="null"/> when the service did not give a usable one.</param>
internal sealed record WanLookup(string Address, GeoPoint? Location);
