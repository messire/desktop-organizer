using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.Tests.Unit.Services;

/// <summary>
/// Unit tests for <see cref="UpdateChannelParser"/> (ADR-052): the persisted <c>user.config</c> value
/// round-trips, and anything unrecognized means Stable.
/// </summary>
[Trait(UnitTests, "DesktopOrganizer.Services")]
public class UpdateChannelParserTests
{
    /// <summary>Verifies tolerant parsing of the persisted value.</summary>
    /// <param name="value">The persisted value.</param>
    /// <param name="expected">The expected channel.</param>
    [Theory]
    [InlineData("Stable", UpdateChannel.Stable)]
    [InlineData("Preview", UpdateChannel.Preview)]
    [InlineData("preview", UpdateChannel.Preview)]
    [InlineData(" Preview ", UpdateChannel.Preview)]
    [InlineData("", UpdateChannel.Stable)]
    [InlineData(null, UpdateChannel.Stable)]
    [InlineData("1", UpdateChannel.Stable)]
    [InlineData("Nightly", UpdateChannel.Stable)]
    public void ParseOrStable_ReturnsExpectedChannel(string? value, UpdateChannel expected)
    {
        Assert.Equal(expected, UpdateChannelParser.ParseOrStable(value));
    }

    /// <summary>Verifies that every channel persists as its member name and parses back to itself.</summary>
    /// <param name="channel">The channel under test.</param>
    [Theory]
    [InlineData(UpdateChannel.Stable)]
    [InlineData(UpdateChannel.Preview)]
    public void ToPersistedValue_RoundTrips(UpdateChannel channel)
    {
        var persisted = UpdateChannelParser.ToPersistedValue(channel);

        Assert.Equal(channel.ToString(), persisted);
        Assert.Equal(channel, UpdateChannelParser.ParseOrStable(persisted));
    }

    /// <summary>Verifies that the enum's default value is the product default, Stable.</summary>
    [Fact]
    public void Default_IsStable()
    {
        Assert.Equal(UpdateChannel.Stable, default(UpdateChannel));
    }
}
