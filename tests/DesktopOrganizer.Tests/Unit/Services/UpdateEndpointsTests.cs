using DesktopOrganizer.Services.Updates;

namespace DesktopOrganizer.Tests.Unit.Services;

/// <summary>
/// Unit tests for <see cref="UpdateEndpoints.TryGetTrustedReleaseUrl"/> (M4, release-hardening review):
/// validates a GitHub release API response's <c>html_url</c> structurally (scheme, host, path) via
/// <see cref="Uri"/> rather than a raw string prefix.
/// </summary>
[Trait(UnitTests, nameof(DesktopOrganizer.Services))]
public class UpdateEndpointsTests
{
    /// <summary>A well-formed, absolute release URL under this project's own repository is trusted and returned as its own <see cref="Uri.AbsoluteUri"/>.</summary>
    [Fact]
    public void TryGetTrustedReleaseUrl_OwnRepositoryReleaseUrl_ReturnsAbsoluteUri()
    {
        const string url = "https://github.com/messire/desktop-organizer/releases/tag/v1.3.0";

        var result = UpdateEndpoints.TryGetTrustedReleaseUrl(url);

        Assert.Equal(url, result);
    }

    /// <summary><see langword="null"/> input is rejected.</summary>
    [Fact]
    public void TryGetTrustedReleaseUrl_Null_ReturnsNull()
    {
        Assert.Null(UpdateEndpoints.TryGetTrustedReleaseUrl(null));
    }

    /// <summary>A <c>javascript:</c> URL is rejected.</summary>
    [Fact]
    public void TryGetTrustedReleaseUrl_JavascriptScheme_ReturnsNull()
    {
        Assert.Null(UpdateEndpoints.TryGetTrustedReleaseUrl("javascript:alert(1)"));
    }

    /// <summary>A <c>file:</c> URL is rejected.</summary>
    [Fact]
    public void TryGetTrustedReleaseUrl_FileScheme_ReturnsNull()
    {
        Assert.Null(UpdateEndpoints.TryGetTrustedReleaseUrl(@"file:///C:/Windows/System32/cmd.exe"));
    }

    /// <summary>A plain (unencrypted) <c>http://</c> URL is rejected — only <c>https://</c> is trusted.</summary>
    [Fact]
    public void TryGetTrustedReleaseUrl_PlainHttpScheme_ReturnsNull()
    {
        Assert.Null(UpdateEndpoints.TryGetTrustedReleaseUrl("http://github.com/messire/desktop-organizer/releases/tag/v1.0.0"));
    }

    /// <summary>A malformed/quoted string that doesn't parse as an absolute URI at all is rejected.</summary>
    /// <param name="value">The malformed/quoted string under test.</param>
    [Theory]
    [InlineData("\"https://github.com/messire/desktop-organizer\" & calc.exe")]
    [InlineData("not a url at all")]
    [InlineData("")]
    public void TryGetTrustedReleaseUrl_MalformedOrQuotedString_ReturnsNull(string value)
    {
        Assert.Null(UpdateEndpoints.TryGetTrustedReleaseUrl(value));
    }

    /// <summary>An https URL on a lookalike host (not exactly <c>github.com</c>) is rejected.</summary>
    /// <param name="value">The lookalike-host URL under test.</param>
    [Theory]
    [InlineData("https://github.com.evil.example/messire/desktop-organizer/releases/tag/v1.0.0")]
    [InlineData("https://evil.example/github.com/messire/desktop-organizer/releases/tag/v1.0.0")]
    [InlineData("https://notgithub.com/messire/desktop-organizer/releases/tag/v1.0.0")]
    public void TryGetTrustedReleaseUrl_LookalikeHost_ReturnsNull(string value)
    {
        Assert.Null(UpdateEndpoints.TryGetTrustedReleaseUrl(value));
    }

    /// <summary>A github.com URL for a DIFFERENT repository/org is rejected — only this project's own repository is trusted.</summary>
    [Fact]
    public void TryGetTrustedReleaseUrl_DifferentRepository_ReturnsNull()
    {
        Assert.Null(UpdateEndpoints.TryGetTrustedReleaseUrl("https://github.com/someone-else/SomeOtherRepo/releases/tag/v1.0.0"));
    }

    /// <summary>The repository was renamed: a release page under the OLD name is no longer this project's own (ADR-052 endpoint update).</summary>
    [Fact]
    public void TryGetTrustedReleaseUrl_OldRepositoryName_ReturnsNull()
    {
        Assert.Null(UpdateEndpoints.TryGetTrustedReleaseUrl("https://github.com/messire/DesktopOrganizer/releases/tag/v1.0.0"));
    }

    /// <summary>A release asset of this repository is a trusted installer download (ADR-052).</summary>
    [Fact]
    public void TryGetTrustedDownloadUrl_OwnReleaseAsset_ReturnsAbsoluteUri()
    {
        const string url = "https://github.com/messire/desktop-organizer/releases/download/v1.0.1/DesktopOrganizer-Setup-1.0.1.exe";

        Assert.Equal(url, UpdateEndpoints.TryGetTrustedDownloadUrl(url));
    }

    /// <summary>Anything that is not a release asset of this repository is never downloaded.</summary>
    /// <param name="value">The candidate URL.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("http://github.com/messire/desktop-organizer/releases/download/v1.0.1/DesktopOrganizer-Setup-1.0.1.exe")]
    [InlineData("https://github.com/messire/desktop-organizer/releases/tag/v1.0.1")]
    [InlineData("https://github.com/messire/desktop-organizer/archive/refs/tags/v1.0.1.zip")]
    [InlineData("https://github.com/someone/else/releases/download/v1.0.1/DesktopOrganizer-Setup-1.0.1.exe")]
    [InlineData("https://objects.githubusercontent.com/messire/desktop-organizer/releases/download/v1.0.1/x.exe")]
    [InlineData("https://github.com:8443/messire/desktop-organizer/releases/download/v1.0.1/DesktopOrganizer-Setup-1.0.1.exe")]
    [InlineData("https://github.com/messire/desktop-organizer/releases/download/v1.0.1/DesktopOrganizer-Setup-1.0.1.exe?x=1")]
    [InlineData("not a url")]
    public void TryGetTrustedDownloadUrl_Untrusted_ReturnsNull(string? value)
    {
        Assert.Null(UpdateEndpoints.TryGetTrustedDownloadUrl(value));
    }

    /// <summary>The releases API endpoint targets this repository's release list (not <c>/releases/latest</c>, which never returns pre-releases).</summary>
    [Fact]
    public void ApiReleasesUrl_ListsThisRepositorysReleases()
    {
        Assert.StartsWith("https://api.github.com/repos/" + UpdateEndpoints.Repo + "/releases?", UpdateEndpoints.ApiReleasesUrl, StringComparison.Ordinal);
    }

    /// <summary>The centralized public links are absolute https URLs.</summary>
    [Fact]
    public void PublicLinks_AreAbsoluteHttpsUrls()
    {
        foreach (var url in new[] { UpdateEndpoints.PublicSiteUrl, UpdateEndpoints.SupportUrl, UpdateEndpoints.PrivacyPolicyUrl })
        {
            Assert.True(Uri.TryCreate(url, UriKind.Absolute, out var uri), url);
            Assert.Equal(Uri.UriSchemeHttps, uri!.Scheme);
        }
    }

    /// <summary>The "Project page" link resolves through the single public-site constant.</summary>
    [Fact]
    public void ProjectPageUrl_EqualsPublicSiteUrl()
    {
        Assert.Equal(UpdateEndpoints.PublicSiteUrl, UpdateEndpoints.ProjectPageUrl);
    }

    /// <summary>"Report a problem" no longer points at the private repository's issue tracker.</summary>
    [Fact]
    public void SupportUrl_IsNotThePrivateIssueTracker()
    {
        Assert.NotEqual(UpdateEndpoints.IssuesUrl, UpdateEndpoints.SupportUrl);
        Assert.Equal(UpdateEndpoints.PublicSiteUrl, UpdateEndpoints.SupportUrl);
    }
}
