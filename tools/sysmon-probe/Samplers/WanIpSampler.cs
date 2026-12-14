using System.Net.Http;
using System.Globalization;
using System.Text;

namespace SysmonProbe.Samplers;

/// <summary>
/// WAN IP: one HTTPS GET (plain-text body) every 15 min, only with <c>--wan</c> (off by default: outgoing request to
/// a third-party service). The sampling thread only queues this instance as an <see cref="IThreadPoolWorkItem"/>
/// (no allocation); the request itself runs on the thread pool. Excluded from the allocation gate.
/// </summary>
internal sealed class WanIpSampler : ISampler, IThreadPoolWorkItem
{
    /// <summary>Probe-only endpoint; the production endpoint is chosen in ADR-051.</summary>
    public const string Endpoint = "https://api.ipify.org";

    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10) };

    private int inFlight;
    private Task? last;

    public WanIpSampler(int steadyCalls) => this.Stats = new SamplerStats(steadyCalls);

    public string Name => "wan";

    public int PeriodSeconds => 15 * 60;

    public bool ExcludedFromAllocationGate => true;

    public SamplerStats Stats { get; }

    public string? Address { get; private set; }

    public string? LastError { get; private set; }

    public double LastRequestMs { get; private set; }

    public void Sample(long nowTicks)
    {
        if (Interlocked.CompareExchange(ref this.inFlight, 1, 0) != 0)
        {
            return;
        }

        ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
    }

    public void Execute() => this.last = this.FetchAsync();

    public void AppendValues(StringBuilder sb)
    {
        sb.Append("endpoint=").Append(Endpoint)
          .Append(" wan=").Append(this.Address ?? "n/a")
          .Append(" request_ms=").Append(this.LastRequestMs.ToString("0", CultureInfo.InvariantCulture));
        if (this.LastError is not null)
        {
            sb.Append(" error=").Append(this.LastError);
        }
    }

    public void Dispose()
    {
        try
        {
            _ = this.last?.Wait(TimeSpan.FromSeconds(11));
        }
        catch (AggregateException)
        {
            // FetchAsync records its own errors; nothing to add at shutdown.
        }
    }

    private async Task FetchAsync()
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var body = await Client.GetStringAsync(new Uri(Endpoint)).ConfigureAwait(false);
            this.Address = body.Trim();
            this.LastError = null;
        }
        catch (HttpRequestException ex)
        {
            this.LastError = ex.Message;
        }
        catch (TaskCanceledException ex)
        {
            this.LastError = ex.Message;
        }
        finally
        {
            this.LastRequestMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Volatile.Write(ref this.inFlight, 0);
        }
    }
}
