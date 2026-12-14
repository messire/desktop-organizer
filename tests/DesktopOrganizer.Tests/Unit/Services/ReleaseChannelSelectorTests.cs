using DesktopOrganizer.Core;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Services.Updates;

namespace DesktopOrganizer.Tests.Unit.Services;

/// <summary>
/// Unit tests for <see cref="ReleaseChannelSelector"/> (ADR-052): which release each update channel
/// offers, and when a Stable-channel check on a preview build becomes a rollback.
/// </summary>
[Trait(UnitTests, "DesktopOrganizer.Services")]
public class ReleaseChannelSelectorTests
{
    /// <summary>Verifies every channel/current/published combination the ADR's decision table lists.</summary>
    /// <param name="current">The running build's version.</param>
    /// <param name="channel">The selected channel.</param>
    /// <param name="published">Published tags; a trailing <c>*</c> marks a release GitHub flags as pre-release.</param>
    /// <param name="expectedStatus">The expected outcome.</param>
    /// <param name="expectedVersion">The expected offered version, or <see langword="null"/>.</param>
    [Theory]
    [InlineData("1.0.1", UpdateChannel.Stable, "v1.0.1", UpdateCheckStatus.UpToDate, null)]
    [InlineData("1.0.1", UpdateChannel.Stable, "v1.0.1,v1.1.0", UpdateCheckStatus.UpdateAvailable, "1.1.0")]
    [InlineData("1.0.1", UpdateChannel.Stable, "v1.0.1,v1.1.0-preview.1*", UpdateCheckStatus.UpToDate, null)]
    [InlineData("1.0.1", UpdateChannel.Preview, "v1.0.1,v1.1.0-preview.1*", UpdateCheckStatus.UpdateAvailable, "1.1.0-preview.1")]
    [InlineData("1.0.1", UpdateChannel.Preview, "v1.0.1,v1.1.0-preview.1*,v1.1.0-preview.2*", UpdateCheckStatus.UpdateAvailable, "1.1.0-preview.2")]
    [InlineData("1.1.0-preview.1", UpdateChannel.Preview, "v1.0.1,v1.1.0-preview.1*,v1.1.0-preview.2*", UpdateCheckStatus.UpdateAvailable, "1.1.0-preview.2")]
    [InlineData("1.1.0-preview.2", UpdateChannel.Preview, "v1.0.1,v1.1.0-preview.2*,v1.1.0", UpdateCheckStatus.UpdateAvailable, "1.1.0")]
    [InlineData("1.1.0-preview.2", UpdateChannel.Preview, "v1.0.1,v1.1.0-preview.2*", UpdateCheckStatus.UpToDate, null)]
    [InlineData("1.1.0-preview.2", UpdateChannel.Stable, "v1.0.1,v1.1.0-preview.2*", UpdateCheckStatus.RollbackAvailable, "1.0.1")]
    [InlineData("1.1.0-preview.2", UpdateChannel.Stable, "v1.0.1,v1.1.0-preview.2*,v1.1.0", UpdateCheckStatus.UpdateAvailable, "1.1.0")]
    [InlineData("1.1.0-preview.2", UpdateChannel.Stable, "v1.1.0-preview.2*", UpdateCheckStatus.NoReleases, null)]
    [InlineData("1.2.0", UpdateChannel.Stable, "v1.0.1", UpdateCheckStatus.UpToDate, null)]
    [InlineData("1.2.0", UpdateChannel.Preview, "v1.0.1,v1.2.0-preview.3*", UpdateCheckStatus.UpToDate, null)]
    [InlineData("1.0.1", UpdateChannel.Stable, "v1.1.0*", UpdateCheckStatus.NoReleases, null)]
    [InlineData("1.0.1", UpdateChannel.Preview, "", UpdateCheckStatus.NoReleases, null)]
    public void Select_ReturnsExpectedOffer(string current, UpdateChannel channel, string published, UpdateCheckStatus expectedStatus, string? expectedVersion)
    {
        var releases = published
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(Candidate)
            .ToList();

        var result = ReleaseChannelSelector.Select(releases, Parse(current), channel);

        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal(expectedVersion, result.LatestVersion);
    }

    /// <summary>Verifies that the offered release carries its own page and installer package through.</summary>
    [Fact]
    public void Select_Offer_CarriesReleaseUrlAndPackage()
    {
        var package = new UpdatePackage("1.0.1", "DesktopOrganizer-Setup-1.0.1.exe", "https://github.com/messire/desktop-organizer/releases/download/v1.0.1/DesktopOrganizer-Setup-1.0.1.exe", new string('a', 64), 10);
        var release = new ReleaseCandidate(Parse("1.0.1"), IsPrerelease: false, "https://github.com/messire/desktop-organizer/releases/tag/v1.0.1", package);

        var result = ReleaseChannelSelector.Select([release], Parse("1.1.0-preview.1"), UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.RollbackAvailable, result.Status);
        Assert.Equal("https://github.com/messire/desktop-organizer/releases/tag/v1.0.1", result.ReleaseUrl);
        Assert.Same(package, result.Package);
    }

    /// <summary>Verifies that build metadata never shows in the offered version.</summary>
    [Fact]
    public void Select_BuildMetadata_IsNotShown()
    {
        var release = new ReleaseCandidate(Parse("v1.1.0+abc123"), IsPrerelease: false, UpdateEndpoints.ReleasesUrl, Package: null);

        var result = ReleaseChannelSelector.Select([release], Parse("1.0.0"), UpdateChannel.Stable);

        Assert.Equal("1.1.0", result.LatestVersion);
    }

    private static ReleaseCandidate Candidate(string spec)
    {
        var flagged = spec.EndsWith('*');
        var tag = flagged ? spec[..^1] : spec;
        var version = Parse(tag);
        return new ReleaseCandidate(version, flagged || version.Prerelease is not null, UpdateEndpoints.ReleasesUrl, Package: null);
    }

    private static SemVersion Parse(string text)
    {
        Assert.True(SemVersion.TryParse(text, out var version), text);
        return version!;
    }
}
