using System.Net.Http;
using DesktopOrganizer.Services;

namespace DesktopOrganizer.Tests.Unit.Services;

/// <summary>
/// Tests for <see cref="WanIpProvider"/> with an injected lookup (no network): validation, keeping the last value
/// on failure, idempotent start and a clean stop.
/// </summary>
[Trait(UnitTests, nameof(DesktopOrganizer.Services))]
public class WanIpProviderTests
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    /// <summary>The endpoint is the agreed HTTPS plain-text service.</summary>
    [Fact]
    public void Endpoint_IsHttpsIpify()
    {
        Assert.Equal("https://api.ipify.org", WanIpProvider.Endpoint);
        Assert.Equal(TimeSpan.FromMinutes(15), WanIpProvider.RefreshInterval);
        Assert.Equal(TimeSpan.FromSeconds(5), WanIpProvider.RequestTimeout);
    }

    /// <summary>Only real IPv4/IPv6 literals pass validation; they are returned trimmed and canonical.</summary>
    /// <param name="body">Response body.</param>
    /// <param name="expected">Canonical address text.</param>
    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("  203.0.113.7\n", "203.0.113.7")]
    [InlineData("2001:db8::1", "2001:db8::1")]
    public void TryParseAddress_ValidAddress_ReturnsCanonicalText(string body, string expected)
    {
        Assert.True(WanIpProvider.TryParseAddress(body, out var address));
        Assert.Equal(expected, address);
    }

    /// <summary>HTML, empty text, bare numbers and out-of-range octets are rejected.</summary>
    /// <param name="body">Response body.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<html>captive portal</html>")]
    [InlineData("1")]
    [InlineData("300.1.1.1")]
    [InlineData("203.0.113.7 and more")]
    public void TryParseAddress_Invalid_ReturnsFalse(string? body)
    {
        Assert.False(WanIpProvider.TryParseAddress(body, out _));
    }

    /// <summary>Start runs the lookup, publishes the address and calls back once for an unchanged answer.</summary>
    [Fact]
    public void Start_PublishesAddressAndNotifies()
    {
        var changes = 0;
        using var sut = new WanIpProvider(_ => Task.FromResult<string?>("203.0.113.7"), TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10));

        sut.Start(() => Interlocked.Increment(ref changes));

        Assert.True(SpinWait.SpinUntil(() => sut.Latest == "203.0.113.7", WaitLimit));
        Thread.Sleep(100); // several more lookups returning the same answer
        Assert.Equal(1, Volatile.Read(ref changes));
    }

    /// <summary>A failed lookup keeps the previous address and is retried.</summary>
    [Fact]
    public void Failure_KeepsLastValueAndRetries()
    {
        var calls = 0;

        // The fourth lookup is held until the test has checked the value kept across the two failures, so the
        // retry loop (10 ms apart) cannot publish the recovered address before that assertion runs.
        var recovered = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string?> Fetch(CancellationToken token)
        {
            return Interlocked.Increment(ref calls) switch
            {
                1 => Task.FromResult<string?>("203.0.113.7"),
                2 => Task.FromResult<string?>(null),
                3 => throw new HttpRequestException("offline"),
                _ => recovered.Task,
            };
        }

        using var sut = new WanIpProvider(Fetch, TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10));
        sut.Start(() => { });

        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref calls) >= 4, WaitLimit));
        Assert.Equal("203.0.113.7", sut.Latest);
        recovered.SetResult("198.51.100.2");
        Assert.True(SpinWait.SpinUntil(() => sut.Latest == "198.51.100.2", WaitLimit));
    }

    /// <summary>Calling Start twice does not start a second loop.</summary>
    [Fact]
    public void Start_Twice_RunsOneLoop()
    {
        var calls = 0;
        using var sut = new WanIpProvider(
            _ =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult<string?>("203.0.113.7");
            },
            TimeSpan.FromHours(1),
            TimeSpan.FromHours(1));

        sut.Start(() => { });
        sut.Start(() => { });

        Assert.True(SpinWait.SpinUntil(() => sut.Latest is not null, WaitLimit));
        Thread.Sleep(100);
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    /// <summary>Stop forgets the address and ends the loop; a restart looks up again.</summary>
    [Fact]
    public void Stop_ForgetsAddressStopsLookupsAndAllowsRestart()
    {
        var calls = 0;
        using var sut = new WanIpProvider(
            _ =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult<string?>("203.0.113.7");
            },
            TimeSpan.FromMilliseconds(10),
            TimeSpan.FromMilliseconds(10));
        sut.Start(() => { });
        Assert.True(SpinWait.SpinUntil(() => sut.Latest is not null, WaitLimit));

        sut.Stop();
        Thread.Sleep(50);
        var stoppedAt = Volatile.Read(ref calls);
        Thread.Sleep(100);

        Assert.Null(sut.Latest);
        Assert.Equal(stoppedAt, Volatile.Read(ref calls));

        sut.Start(() => { });
        Assert.True(SpinWait.SpinUntil(() => sut.Latest is not null, WaitLimit));
    }
}
