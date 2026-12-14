namespace DesktopOrganizer.Services.Abstractions;

/// <summary>
/// Which of the five shapes an <see cref="UpdateCheckResult"/> can take.
/// </summary>
public enum UpdateCheckStatus
{
    /// <summary>The current build is the same as or newer than the newest release of the selected channel.</summary>
    UpToDate,

    /// <summary>A newer release is published in the selected channel — <see cref="UpdateCheckResult.LatestVersion"/>/<see cref="UpdateCheckResult.ReleaseUrl"/> are set.</summary>
    UpdateAvailable,

    /// <summary>The repository has no published releases in the selected channel.</summary>
    NoReleases,

    /// <summary>The check could not be completed — see <see cref="UpdateCheckResult.FailureKind"/> for why.</summary>
    Failed,

    /// <summary>
    /// The running build is a pre-release, the selected channel is <see cref="UpdateChannel.Stable"/>,
    /// and the newest stable release is LOWER than the running build (ADR-052): installing it rolls the
    /// app back to Stable without a reinstall. <see cref="UpdateCheckResult.LatestVersion"/>/
    /// <see cref="UpdateCheckResult.ReleaseUrl"/> are set, as for <see cref="UpdateAvailable"/>.
    /// </summary>
    RollbackAvailable,
}

/// <summary>
/// Why an <see cref="UpdateCheckStatus.Failed"/> check failed, coarse enough to show a helpful (but still
/// generic — no exception text, no stack trace) inline message.
/// </summary>
public enum UpdateCheckFailureKind
{
    /// <summary>Not applicable — the check did not fail.</summary>
    None,

    /// <summary>The request could not reach GitHub at all (DNS/TLS/connection failure).</summary>
    Network,

    /// <summary>The request did not complete within the 10-second timeout.</summary>
    Timeout,

    /// <summary>GitHub responded <c>403</c>/<c>429</c> (unauthenticated rate limit, ~60 requests/hour).</summary>
    RateLimited,

    /// <summary>
    /// GitHub responded with something this checker cannot make sense of: a non-success status other
    /// than <c>404</c>/<c>403</c>/<c>429</c>, a body over the size cap, malformed JSON, or a body that is
    /// not a list of releases.
    /// </summary>
    InvalidResponse,

    /// <summary>Anything else (an unexpected exception this checker did not anticipate).</summary>
    Unexpected,
}

/// <summary>
/// The installer asset of a release that can be downloaded and installed in place (ADR-052): a
/// <c>DesktopOrganizer-Setup-*.exe</c> asset of this project's own repository with a SHA-256 digest
/// published by GitHub.
/// </summary>
/// <param name="Version">The release version, <c>v</c> prefix stripped (e.g. <c>"1.2.0-preview.1"</c>).</param>
/// <param name="FileName">The asset's file name, already validated as a plain <c>DesktopOrganizer-Setup-*.exe</c> name.</param>
/// <param name="DownloadUrl">The asset's <c>browser_download_url</c>, already validated as pointing at this repository.</param>
/// <param name="Sha256">The expected SHA-256 of the file, 64 lowercase hex characters.</param>
/// <param name="Size">The expected size in bytes as reported by GitHub.</param>
public sealed record UpdatePackage(
    string Version,
    string FileName,
    string DownloadUrl,
    string Sha256,
    long Size);

/// <summary>
/// Result of <see cref="IUpdateCheckService.CheckForUpdatesAsync"/>. Construct via the static factory
/// methods below rather than the primary constructor directly — they keep each <see cref="UpdateCheckStatus"/>
/// paired with exactly the fields that make sense for it.
/// </summary>
/// <param name="Status">Which of the outcomes this is.</param>
/// <param name="LatestVersion">
/// The offered release's version string (e.g. <c>"1.3.0"</c>, <c>v</c> prefix stripped), set only for
/// <see cref="UpdateCheckStatus.UpdateAvailable"/> and <see cref="UpdateCheckStatus.RollbackAvailable"/>.
/// </param>
/// <param name="ReleaseUrl">
/// The page to send the user to for an offered release — GitHub's own <c>html_url</c> for the release
/// when it points at this project's own repository, otherwise the repository's releases page as a safe
/// fallback. Set only together with <paramref name="LatestVersion"/>.
/// </param>
/// <param name="FailureKind">Why the check failed; <see cref="UpdateCheckFailureKind.None"/> unless <paramref name="Status"/> is <see cref="UpdateCheckStatus.Failed"/>.</param>
/// <param name="Package">
/// The offered release's installer, when it has one that can be installed in place; <see langword="null"/>
/// otherwise (the UI then only offers the release page).
/// </param>
public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string? LatestVersion,
    string? ReleaseUrl,
    UpdateCheckFailureKind FailureKind,
    UpdatePackage? Package = null)
{
    /// <summary>The current build is already the latest (or newer than any published release).</summary>
    public static UpdateCheckResult UpToDate() => new(UpdateCheckStatus.UpToDate, LatestVersion: null, ReleaseUrl: null, UpdateCheckFailureKind.None);

    /// <summary>A newer release than the current build is published.</summary>
    /// <param name="latestVersion">See <see cref="UpdateCheckResult.LatestVersion"/>.</param>
    /// <param name="releaseUrl">See <see cref="UpdateCheckResult.ReleaseUrl"/>.</param>
    /// <param name="package">See <see cref="UpdateCheckResult.Package"/>.</param>
    public static UpdateCheckResult UpdateAvailable(string latestVersion, string releaseUrl, UpdatePackage? package = null) =>
        new(UpdateCheckStatus.UpdateAvailable, latestVersion, releaseUrl, UpdateCheckFailureKind.None, package);

    /// <summary>The newest stable release is lower than the running pre-release build (see <see cref="UpdateCheckStatus.RollbackAvailable"/>).</summary>
    /// <param name="stableVersion">See <see cref="UpdateCheckResult.LatestVersion"/>.</param>
    /// <param name="releaseUrl">See <see cref="UpdateCheckResult.ReleaseUrl"/>.</param>
    /// <param name="package">See <see cref="UpdateCheckResult.Package"/>.</param>
    public static UpdateCheckResult RollbackAvailable(string stableVersion, string releaseUrl, UpdatePackage? package = null) =>
        new(UpdateCheckStatus.RollbackAvailable, stableVersion, releaseUrl, UpdateCheckFailureKind.None, package);

    /// <summary>The repository has no published releases in the selected channel.</summary>
    public static UpdateCheckResult NoReleases() => new(UpdateCheckStatus.NoReleases, LatestVersion: null, ReleaseUrl: null, UpdateCheckFailureKind.None);

    /// <summary>The check could not be completed.</summary>
    /// <param name="kind">See <see cref="UpdateCheckResult.FailureKind"/>.</param>
    public static UpdateCheckResult Failed(UpdateCheckFailureKind kind) => new(UpdateCheckStatus.Failed, LatestVersion: null, ReleaseUrl: null, kind);
}

/// <summary>
/// Manual, on-demand "is a newer version published" check (release-hardening-1.0.md §G2, channels:
/// ADR-052). Deliberately narrow: there is no persisted "last checked" state and nothing runs this
/// automatically at startup — the Settings window's About section is the only caller. Implementations
/// must never throw: every failure mode — offline, rate-limited, a malformed response — is reported
/// through <see cref="UpdateCheckResult.Status"/>/<see cref="UpdateCheckResult.FailureKind"/>.
/// </summary>
public interface IUpdateCheckService
{
    /// <summary>
    /// Asks GitHub for this project's published releases, picks the newest one of
    /// <paramref name="channel"/> and compares it against the running build's own version (semver
    /// precedence, <see cref="DesktopOrganizer.Core.SemVersion"/>). On <see cref="UpdateChannel.Stable"/>
    /// a running pre-release build is offered the newest stable release even when it is lower
    /// (<see cref="UpdateCheckStatus.RollbackAvailable"/>).
    /// </summary>
    /// <param name="channel">Which releases to consider.</param>
    /// <param name="cancellationToken">Cancels the request; the request also self-cancels after a fixed 10-second timeout regardless.</param>
    /// <returns>The outcome — never throws.</returns>
    Task<UpdateCheckResult> CheckForUpdatesAsync(UpdateChannel channel, CancellationToken cancellationToken = default);
}
