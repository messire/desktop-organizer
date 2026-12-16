using System.Net;
using System.Net.Http;
using DesktopOrganizer.Core;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Services.Diagnostics;
using DesktopOrganizer.Services.Updates;

namespace DesktopOrganizer.Tests.Unit.Services;

/// <summary>
/// Unit tests for <see cref="GitHubReleaseUpdateChecker"/> (release-hardening-1.0.md §G2) against a fake
/// <see cref="HttpMessageHandler"/> — never the real network. Covers every branch of the "single GET,
/// never throws" contract: newer/equal/older/pre-release comparisons per channel (ADR-052), installer
/// asset validation, <c>404</c>/<c>403</c>/timeout/malformed-JSON/oversized-body/untrusted-<c>html_url</c>
/// handling.
/// </summary>
[Trait(UnitTests, "DesktopOrganizer.Services")]
public class GitHubReleaseUpdateCheckerTests
{
    private readonly IAppLog _log = NullAppLog.Instance;

    /// <summary>Verifies that a newer published release is reported as <see cref="UpdateCheckStatus.UpdateAvailable"/> with its version and its own trusted <c>html_url</c>.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_NewerReleasePublished_ReturnsUpdateAvailable()
    {
        var (_, _, newerTag) = BuildRelativeTags();
        var releaseUrl = $"https://github.com/messire/desktop-organizer/releases/tag/{newerTag}";
        var handler = FakeHandler.Ok(ReleaseJson(newerTag, releaseUrl));
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(newerTag.TrimStart('v'), result.LatestVersion);
        Assert.Equal(releaseUrl, result.ReleaseUrl);
    }

    /// <summary>Verifies that a published release exactly matching the running build's own version is reported as <see cref="UpdateCheckStatus.UpToDate"/>.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_SameVersionPublished_ReturnsUpToDate()
    {
        var (currentTag, _, _) = BuildRelativeTags();
        var handler = FakeHandler.Ok(ReleaseJson(currentTag, $"https://github.com/messire/desktop-organizer/releases/tag/{currentTag}"));
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        var result = await sut.CheckForUpdatesAsync(RunningBuildChannel());

        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
        Assert.Null(result.LatestVersion);
        Assert.Null(result.ReleaseUrl);
    }

    /// <summary>Verifies that a published release OLDER than the running build is also reported as <see cref="UpdateCheckStatus.UpToDate"/> (never "downgrade available").</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_OlderReleasePublished_ReturnsUpToDate()
    {
        var (_, olderTag, _) = BuildRelativeTags();
        var handler = FakeHandler.Ok(ReleaseJson(olderTag, $"https://github.com/messire/desktop-organizer/releases/tag/{olderTag}"));
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        // On the running build's own channel: a pre-release build on Stable is offered a rollback instead (ADR-052).
        var result = await sut.CheckForUpdatesAsync(RunningBuildChannel());

        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
    }

    /// <summary>Verifies that a pre-release tag with a newer CORE version still outranks the current release build (semver.org §11.3 does not apply across different core versions).</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_PrereleaseNewerCoreVersion_ReturnsUpdateAvailable()
    {
        var (_, _, newerTag) = BuildRelativeTags();
        var prereleaseTag = $"{newerTag}-beta.1";
        var handler = FakeHandler.Ok(ReleaseJson(prereleaseTag, $"https://github.com/messire/desktop-organizer/releases/tag/{prereleaseTag}"));
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Preview);

        // A newer CORE version, even as a pre-release, still outranks the current release build.
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(prereleaseTag.TrimStart('v'), result.LatestVersion);
    }

    /// <summary>Verifies that the Stable channel never offers a pre-release, however new (ADR-052).</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_StableChannel_IgnoresPrereleases()
    {
        var (_, _, newerTag) = BuildRelativeTags();
        var stableTag = CurrentCoreTag();
        var body = ReleasesJson(
            Release($"{newerTag}-preview.1", prerelease: true),
            Release(stableTag, prerelease: false));
        var sut = new GitHubReleaseUpdateChecker(FakeHandler.Ok(body), _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        // The pre-release is never offered. A release build is up to date with its own core version; a
        // pre-release build of that core version is offered the stable release (semver: 1.2.0 > 1.2.0-preview.1).
        Assert.NotEqual($"{newerTag}-preview.1".TrimStart('v'), result.LatestVersion);
        if (IsRunningPrerelease())
            Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        else
            Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
    }

    /// <summary>Verifies that a release flagged as pre-release by GitHub stays out of Stable even when its tag has no suffix.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_PrereleaseFlagWithoutSuffix_IsPreviewOnly()
    {
        var (_, _, newerTag) = BuildRelativeTags();
        var body = ReleasesJson(Release(newerTag, prerelease: true));

        var stable = await new GitHubReleaseUpdateChecker(FakeHandler.Ok(body), _log).CheckForUpdatesAsync(UpdateChannel.Stable);
        var preview = await new GitHubReleaseUpdateChecker(FakeHandler.Ok(body), _log).CheckForUpdatesAsync(UpdateChannel.Preview);

        Assert.Equal(UpdateCheckStatus.NoReleases, stable.Status);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, preview.Status);
    }

    /// <summary>Verifies that drafts and releases with unparsable tags are skipped rather than failing the check.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_DraftAndJunkReleases_AreSkipped()
    {
        var (_, _, newerTag) = BuildRelativeTags();
        var body = ReleasesJson(
            "{\"tag_name\":\"v99.0.0\",\"draft\":true}",
            "{\"tag_name\":\"nightly\"}",
            "42",
            Release(newerTag, prerelease: false));
        var sut = new GitHubReleaseUpdateChecker(FakeHandler.Ok(body), _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(newerTag.TrimStart('v'), result.LatestVersion);
    }

    /// <summary>Verifies that a valid installer asset with a GitHub SHA-256 digest becomes the result's <see cref="UpdatePackage"/>.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_ReleaseWithInstallerAsset_ReturnsPackage()
    {
        var (_, _, newerTag) = BuildRelativeTags();
        var version = newerTag.TrimStart('v');
        var hash = new string('A', 64);
        var asset = Asset($"DesktopOrganizer-Setup-{version}.exe", newerTag, "sha256:" + hash, 49747075);
        var sut = new GitHubReleaseUpdateChecker(FakeHandler.Ok(ReleasesJson(Release(newerTag, prerelease: false, asset))), _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.NotNull(result.Package);
        Assert.Equal(version, result.Package!.Version);
        Assert.Equal($"DesktopOrganizer-Setup-{version}.exe", result.Package.FileName);
        Assert.Equal($"https://github.com/messire/desktop-organizer/releases/download/{newerTag}/DesktopOrganizer-Setup-{version}.exe", result.Package.DownloadUrl);
        Assert.Equal(new string('a', 64), result.Package.Sha256);
        Assert.Equal(49747075, result.Package.Size);
    }

    /// <summary>Verifies that an asset that is not a plain installer, lacks a digest, or lives elsewhere is never offered for install.</summary>
    /// <param name="name">Asset name.</param>
    /// <param name="digest">Asset digest.</param>
    /// <param name="downloadUrl">Asset download URL; <see langword="null"/> means the normal one for this repository.</param>
    [Theory]
    [InlineData("DesktopOrganizer-Setup-9.9.9.msi", "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", null)]
    [InlineData("..\\DesktopOrganizer-Setup-9.9.9.exe", "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", null)]
    [InlineData("DesktopOrganizer-Setup-9.9.9.exe", null, null)]
    [InlineData("DesktopOrganizer-Setup-9.9.9.exe", "sha1:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", null)]
    [InlineData("DesktopOrganizer-Setup-9.9.9.exe", "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "https://evil.example/DesktopOrganizer-Setup-9.9.9.exe")]
    [InlineData("DesktopOrganizer-Setup-9.9.9.exe", "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "https://github.com/someone/else/releases/download/v9.9.9/DesktopOrganizer-Setup-9.9.9.exe")]
    public async Task CheckForUpdatesAsync_UnusableAsset_OffersReleaseWithoutPackage(string name, string? digest, string? downloadUrl)
    {
        var asset = Asset(name, "v9.9.9", digest, 1000, downloadUrl);
        var sut = new GitHubReleaseUpdateChecker(FakeHandler.Ok(ReleasesJson(Release("v9.9.9", prerelease: false, asset))), _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Null(result.Package);
    }

    /// <summary>Verifies that a body that is valid JSON but not a list of releases is an invalid response.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_BodyNotAnArray_ReturnsFailedInvalidResponse()
    {
        var sut = new GitHubReleaseUpdateChecker(FakeHandler.Ok("{\"tag_name\":\"v9.9.9\"}"), _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Equal(UpdateCheckFailureKind.InvalidResponse, result.FailureKind);
    }

    /// <summary>Verifies that an empty list of releases means "no releases", like the old <c>404</c> on <c>/releases/latest</c>.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_EmptyList_ReturnsNoReleases()
    {
        var sut = new GitHubReleaseUpdateChecker(FakeHandler.Ok("[]"), _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Preview);

        Assert.Equal(UpdateCheckStatus.NoReleases, result.Status);
    }

    /// <summary>Verifies that an <c>html_url</c> not pointing at this project's own GitHub org (<see cref="UpdateEndpoints.TryGetTrustedReleaseUrl"/>) is never opened directly — the fixed <see cref="UpdateEndpoints.ReleasesUrl"/> is used instead.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_UntrustedHtmlUrl_FallsBackToReleasesUrl()
    {
        var (_, _, newerTag) = BuildRelativeTags();
        var handler = FakeHandler.Ok(ReleaseJson(newerTag, "https://evil.example.com/not-us"));
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(UpdateEndpoints.ReleasesUrl, result.ReleaseUrl);
    }

    /// <summary>Verifies that a <c>404</c> (the repository has no releases yet) is reported as <see cref="UpdateCheckStatus.NoReleases"/>, not a failure.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_NotFound_ReturnsNoReleases()
    {
        var handler = FakeHandler.Status(HttpStatusCode.NotFound);
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.NoReleases, result.Status);
    }

    /// <summary>Verifies that both GitHub rate-limit statuses (<c>403</c>/<c>429</c>) map to <see cref="UpdateCheckFailureKind.RateLimited"/>.</summary>
    /// <param name="statusCode">The rate-limit status code under test.</param>
    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task CheckForUpdatesAsync_RateLimitedStatus_ReturnsFailedRateLimited(HttpStatusCode statusCode)
    {
        var handler = FakeHandler.Status(statusCode);
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Equal(UpdateCheckFailureKind.RateLimited, result.FailureKind);
    }

    /// <summary>Verifies that a non-success status other than <c>404</c>/<c>403</c>/<c>429</c> maps to <see cref="UpdateCheckFailureKind.Unexpected"/>.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_ServerError_ReturnsFailedUnexpected()
    {
        var handler = FakeHandler.Status(HttpStatusCode.InternalServerError);
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Equal(UpdateCheckFailureKind.Unexpected, result.FailureKind);
    }

    /// <summary>Verifies that the request self-cancelling via <see cref="TaskCanceledException"/> (simulating <see cref="HttpClient.Timeout"/> firing) maps to <see cref="UpdateCheckFailureKind.Timeout"/>, not an unhandled cancellation.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_TimedOut_ReturnsFailedTimeout()
    {
        var handler = FakeHandler.Throwing(new TaskCanceledException("simulated timeout"));
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Equal(UpdateCheckFailureKind.Timeout, result.FailureKind);
    }

    /// <summary>Verifies that an <see cref="HttpRequestException"/> (no connectivity, DNS/TLS failure) maps to <see cref="UpdateCheckFailureKind.Network"/> and is logged.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_NetworkFailure_ReturnsFailedNetwork()
    {
        var handler = FakeHandler.Throwing(new HttpRequestException("simulated network failure"));
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Equal(UpdateCheckFailureKind.Network, result.FailureKind);
    }

    /// <summary>Verifies that a response body that isn't valid JSON at all maps to <see cref="UpdateCheckFailureKind.InvalidResponse"/> rather than throwing <see cref="System.Text.Json.JsonException"/>.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_MalformedJson_ReturnsFailedInvalidResponse()
    {
        var handler = FakeHandler.Ok("{ this is not valid json");
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Equal(UpdateCheckFailureKind.InvalidResponse, result.FailureKind);
    }

    /// <summary>Verifies that releases missing a usable <c>tag_name</c> are skipped; with nothing left, the result is <see cref="UpdateCheckStatus.NoReleases"/>.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_MissingTagName_IsSkipped()
    {
        var handler = FakeHandler.Ok("[{\"name\":\"Release without a tag_name\"}]");
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.NoReleases, result.Status);
    }

    /// <summary>Verifies that a <c>tag_name</c> that isn't a valid semver (<see cref="SemVersion.TryParse"/> fails) is skipped.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_UnparsableTagName_IsSkipped()
    {
        var handler = FakeHandler.Ok("[{\"tag_name\":\"not-a-version\"}]");
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.NoReleases, result.Status);
    }

    /// <summary>Verifies that a response body over the 2&#160;MB cap maps to <see cref="UpdateCheckFailureKind.InvalidResponse"/> instead of being buffered in full.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_OversizedBody_ReturnsFailedInvalidResponse()
    {
        var hugeJson = "[{\"tag_name\":\"v9.9.9\",\"padding\":\"" + new string('x', 3 * 1024 * 1024) + "\"}]";
        var handler = FakeHandler.Ok(hugeJson);
        var sut = new GitHubReleaseUpdateChecker(handler, _log);

        var result = await sut.CheckForUpdatesAsync(UpdateChannel.Stable);

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Equal(UpdateCheckFailureKind.InvalidResponse, result.FailureKind);
    }

    /// <summary>
    /// Builds three tags relative to the running build's own <see cref="AppVersionInfo.Display"/> — the
    /// current version's own tag, one patch OLDER, and one patch NEWER — so these tests never hardcode
    /// today's project version (which will move on) and stay correct across a future version bump.
    /// </summary>
    private static (string CurrentTag, string OlderTag, string NewerTag) BuildRelativeTags()
    {
        Assert.True(SemVersion.TryParse(AppVersionInfo.Display, out var current), $"AppVersionInfo.Display ('{AppVersionInfo.Display}') must itself be a valid semver.");

        // The running build's own full version, pre-release suffix included (a Preview build is e.g. 1.2.0-preview.1).
        var currentTag = $"v{AppVersionInfo.Display}";
        var olderTag = current!.Patch > 0
            ? $"v{current.Major}.{current.Minor}.{current.Patch - 1}"
            : $"v{current.Major}.{Math.Max(current.Minor - 1, 0)}.0";
        var newerTag = $"v{current.Major}.{current.Minor}.{current.Patch + 1}";

        return (currentTag, olderTag, newerTag);
    }

    /// <summary>The running build's core version as a stable tag, without any pre-release suffix.</summary>
    private static string CurrentCoreTag()
    {
        Assert.True(SemVersion.TryParse(AppVersionInfo.Display, out var current));
        return $"v{current!.Major}.{current.Minor}.{current.Patch}";
    }

    /// <summary>Whether the running build itself is a pre-release (built from the <c>preview</c> branch, ADR-052).</summary>
    private static bool IsRunningPrerelease()
    {
        Assert.True(SemVersion.TryParse(AppVersionInfo.Display, out var current));
        return current!.Prerelease is not null;
    }

    /// <summary>The channel a user of the running build would be on: Preview for a pre-release build, otherwise Stable.</summary>
    private static UpdateChannel RunningBuildChannel() => IsRunningPrerelease() ? UpdateChannel.Preview : UpdateChannel.Stable;

    /// <summary>Builds a GitHub "list releases" JSON body holding one release with just its tag and page.</summary>
    private static string ReleaseJson(string tagName, string htmlUrl) =>
        "[{\"tag_name\":\"" + tagName + "\",\"html_url\":\"" + htmlUrl + "\",\"draft\":false,\"prerelease\":false}]";

    /// <summary>Joins release objects into a GitHub "list releases" JSON array.</summary>
    private static string ReleasesJson(params string[] releases) => "[" + string.Join(",", releases) + "]";

    /// <summary>Builds one release object.</summary>
    private static string Release(string tagName, bool prerelease, params string[] assets) =>
        "{\"tag_name\":\"" + tagName + "\",\"html_url\":\"https://github.com/messire/desktop-organizer/releases/tag/" + tagName +
        "\",\"draft\":false,\"prerelease\":" + (prerelease ? "true" : "false") +
        ",\"assets\":[" + string.Join(",", assets) + "]}";

    /// <summary>Builds one release asset object as GitHub's API returns it.</summary>
    private static string Asset(string name, string tagName, string? digest, long size, string? downloadUrl = null)
    {
        var url = downloadUrl ?? $"https://github.com/messire/desktop-organizer/releases/download/{tagName}/{name}";
        var digestJson = digest is null ? "null" : "\"" + digest + "\"";
        return "{\"name\":" + System.Text.Json.JsonSerializer.Serialize(name) +
            ",\"state\":\"uploaded\",\"size\":" + size.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            ",\"digest\":" + digestJson +
            ",\"browser_download_url\":" + System.Text.Json.JsonSerializer.Serialize(url) + "}";
    }

    /// <summary>A canned-response/canned-exception <see cref="HttpMessageHandler"/> for these tests.</summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _responder;

        private FakeHandler(Func<HttpResponseMessage> responder) => _responder = responder;

        public static FakeHandler Ok(string jsonBody) => new(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(jsonBody),
        });

        public static FakeHandler Status(HttpStatusCode statusCode) => new(() => new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(string.Empty),
        });

        public static FakeHandler Throwing(Exception exception) => new(() => throw exception);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_responder());
    }
}
