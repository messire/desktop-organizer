namespace DesktopOrganizer.Services.Updates;

/// <summary>
/// The fixed set of URLs the update-check feature (release-hardening-1.0.md §G2) and the About section's
/// "Links" row talk to — every one a compile-time constant, never user-configurable (this project has no
/// settings surface for "which repository/URL to check", by design).
/// </summary>
public static class UpdateEndpoints
{
    /// <summary>The GitHub <c>owner/repo</c> slug this project is published under.</summary>
    public const string Repo = "messire/desktop-organizer";

    /// <summary>
    /// GitHub REST API endpoint listing this repository's published releases, newest first (ADR-052): the
    /// channel-aware check needs pre-releases too, which <c>/releases/latest</c> never returns. Drafts are
    /// not listed for an unauthenticated caller. 30 entries is GitHub's default page size and comfortably
    /// covers the newest stable release even after a run of pre-releases.
    /// </summary>
    public const string ApiReleasesUrl = "https://api.github.com/repos/messire/desktop-organizer/releases?per_page=30";

    /// <summary>The repository's releases page — the "View release" fallback when a release's own <c>html_url</c> isn't trusted (see <see cref="TryGetTrustedReleaseUrl"/>).</summary>
    public const string ReleasesUrl = "https://github.com/messire/desktop-organizer/releases";

    /// <summary>Pre-filled "new issue" page of the source repository. Not used anywhere in <c>src</c>: it is not linked from the UI (see <see cref="SupportUrl"/>) and only tests reference it, to pin that <see cref="SupportUrl"/> is not this page.</summary>
    public const string IssuesUrl = "https://github.com/messire/desktop-organizer/issues/new";

    /// <summary>
    /// The public web page of the product — the single place every user-facing "project"/"support"/
    /// "privacy" link resolves to, so switching to the owner's real public page is a one-constant change.
    /// </summary>
    /// <remarks>Owner's public site (GitHub Pages, separate public site-only repository; the source repository stays private). Changing the address is a one-constant edit here plus the Partner Center listing fields.</remarks>
    public const string PublicSiteUrl = "https://messire.github.io/desktop-organizer-site/";

    /// <summary>Where "Report a problem" leads — currently <see cref="PublicSiteUrl"/>, see there.</summary>
    public const string SupportUrl = PublicSiteUrl;

    /// <summary>The privacy-policy page for the Store listing (<see cref="PublicSiteUrl"/> + <c>privacy</c>). Not used by any code yet (no in-app link points at it); it is the single place the address is recorded.</summary>
    public const string PrivacyPolicyUrl = PublicSiteUrl + "privacy";

    /// <summary>The About section's "Project page" link — <see cref="PublicSiteUrl"/>.</summary>
    public const string ProjectPageUrl = PublicSiteUrl;

    /// <summary>Path prefix every trusted <c>html_url</c> must have — GitHub's own API response for OUR release, never blindly trusted third-party content.</summary>
    private const string TrustedPathPrefix = "/messire/desktop-organizer/";

    /// <summary>Path prefix every trusted installer download URL must have (<c>browser_download_url</c> of one of OUR release assets).</summary>
    private const string TrustedDownloadPathPrefix = TrustedPathPrefix + "releases/download/";

    /// <summary>
    /// M4 (release-hardening review): validates <paramref name="htmlUrl"/> as an absolute
    /// <c>https://github.com/messire/desktop-organizer/…</c> URL — the only <c>html_url</c> value from the
    /// release-check API response this checker will ever open directly, rather than falling back to the
    /// fixed <see cref="ReleasesUrl"/>. Validated via <see cref="Uri"/> (scheme, host, and path parsed and
    /// compared structurally) rather than a raw string prefix, so a value such as
    /// <c>https://github.com.evil.example/…</c> or <c>https://evil.example/redirect?=https://github.com/…</c>
    /// — which a naive <c>StartsWith("https://github.com/messire/")</c> could be tricked by by construction
    /// only in degenerate cases, but which is still safer to reject via structural parsing — cannot pass.
    /// </summary>
    /// <param name="htmlUrl">The <c>html_url</c> field from the GitHub releases API response, or <see langword="null"/>.</param>
    /// <returns>
    /// The trusted URL's own <see cref="Uri.AbsoluteUri"/> (the canonical form <see cref="Uri"/> parsed it
    /// into, not necessarily byte-identical to <paramref name="htmlUrl"/>) if it is trusted; otherwise
    /// <see langword="null"/>.
    /// </returns>
    public static string? TryGetTrustedReleaseUrl(string? htmlUrl)
    {
        if (htmlUrl is null) return null;
        if (!Uri.TryCreate(htmlUrl, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps) return null;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return null;
        if (!uri.AbsolutePath.StartsWith(TrustedPathPrefix, StringComparison.OrdinalIgnoreCase)) return null;

        return uri.AbsoluteUri;
    }

    /// <summary>
    /// ADR-052: validates <paramref name="downloadUrl"/> (a release asset's <c>browser_download_url</c>) as
    /// an absolute <c>https://github.com/messire/desktop-organizer/releases/download/…</c> URL — the only
    /// kind of URL the in-place updater ever downloads an installer from. GitHub then redirects to its own
    /// asset storage host; that redirect is followed by <see cref="System.Net.Http.HttpClient"/> and the
    /// downloaded bytes are verified against the published SHA-256 regardless of where they came from.
    /// Same structural checks as <see cref="TryGetTrustedReleaseUrl"/>, plus no query string or fragment.
    /// </summary>
    /// <param name="downloadUrl">The <c>browser_download_url</c> field of a release asset, or <see langword="null"/>.</param>
    /// <returns>The trusted URL's canonical <see cref="Uri.AbsoluteUri"/>, or <see langword="null"/>.</returns>
    public static string? TryGetTrustedDownloadUrl(string? downloadUrl)
    {
        if (downloadUrl is null) return null;
        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps) return null;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return null;
        if (!uri.IsDefaultPort) return null;
        if (uri.Query.Length > 0 || uri.Fragment.Length > 0) return null;
        if (!uri.AbsolutePath.StartsWith(TrustedDownloadPathPrefix, StringComparison.OrdinalIgnoreCase)) return null;

        return uri.AbsoluteUri;
    }
}
