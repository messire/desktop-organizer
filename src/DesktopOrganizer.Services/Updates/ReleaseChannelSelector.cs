using System.Globalization;
using DesktopOrganizer.Core;
using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.Services.Updates;

/// <summary>
/// One published GitHub Release as the channel selector sees it (ADR-052).
/// </summary>
/// <param name="Version">The release's version, parsed from its tag.</param>
/// <param name="IsPrerelease">
/// <see langword="true"/> when GitHub marks the release as a pre-release OR its tag carries a semver
/// pre-release suffix (<c>-preview.N</c>): either one keeps it out of <see cref="UpdateChannel.Stable"/>.
/// </param>
/// <param name="ReleaseUrl">The trusted page to open for this release (never <see langword="null"/>: falls back to the releases page).</param>
/// <param name="Package">The release's in-place installer, or <see langword="null"/> when it has no usable one.</param>
internal sealed record ReleaseCandidate(SemVersion Version, bool IsPrerelease, string ReleaseUrl, UpdatePackage? Package);

/// <summary>
/// The pure decision part of the update check (ADR-052): given every published release, the running
/// build's version and the selected channel, which release (if any) to offer and whether it is an
/// update or a rollback. Kept free of HTTP/JSON so every rule is unit-testable on its own.
/// </summary>
internal static class ReleaseChannelSelector
{
    /// <summary>
    /// Picks the release to offer.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><see cref="UpdateChannel.Stable"/> considers only non-pre-releases; <see cref="UpdateChannel.Preview"/> considers all.</item>
    /// <item>The newest considered release (semver precedence) is the target.</item>
    /// <item>Target newer than the running build → <see cref="UpdateCheckStatus.UpdateAvailable"/>.</item>
    /// <item>Channel Stable, running build is a pre-release, target lower → <see cref="UpdateCheckStatus.RollbackAvailable"/>.</item>
    /// <item>Otherwise → <see cref="UpdateCheckStatus.UpToDate"/>; nothing considered → <see cref="UpdateCheckStatus.NoReleases"/>.</item>
    /// </list>
    /// A stable build on the Preview channel is offered a pre-release only when it is newer (semver puts
    /// <c>1.2.0-preview.1</c> below <c>1.2.0</c>), and a preview build on the Preview channel is offered
    /// the stable release of the same version once it ships — so switching channels never offers a
    /// sideways move.
    /// </remarks>
    /// <param name="releases">Every published release.</param>
    /// <param name="current">The running build's own version.</param>
    /// <param name="channel">The selected channel.</param>
    /// <returns>The outcome to show.</returns>
    public static UpdateCheckResult Select(IEnumerable<ReleaseCandidate> releases, SemVersion current, UpdateChannel channel)
    {
        ArgumentNullException.ThrowIfNull(releases);
        ArgumentNullException.ThrowIfNull(current);

        ReleaseCandidate? best = null;
        foreach (var release in releases)
        {
            if (channel == UpdateChannel.Stable && release.IsPrerelease) continue;
            if (best is null || release.Version.CompareTo(best.Version) > 0) best = release;
        }

        if (best is null) return UpdateCheckResult.NoReleases();

        var comparison = best.Version.CompareTo(current);
        if (comparison > 0)
            return UpdateCheckResult.UpdateAvailable(Display(best.Version), best.ReleaseUrl, best.Package);

        if (comparison < 0 && channel == UpdateChannel.Stable && current.Prerelease is not null)
            return UpdateCheckResult.RollbackAvailable(Display(best.Version), best.ReleaseUrl, best.Package);

        return UpdateCheckResult.UpToDate();
    }

    /// <summary>
    /// The user-facing form of a release version: no <c>v</c> prefix (consistent with
    /// <c>AppVersionInfo.Display</c>) and no build metadata.
    /// </summary>
    /// <param name="version">The version to show.</param>
    /// <returns>For example <c>"1.2.0"</c> or <c>"1.2.0-preview.1"</c>.</returns>
    internal static string Display(SemVersion version)
    {
        var core = string.Create(CultureInfo.InvariantCulture, $"{version.Major}.{version.Minor}.{version.Patch}");
        return version.Prerelease is null ? core : core + "-" + version.Prerelease;
    }
}
