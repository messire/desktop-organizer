using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopOrganizer.Core;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Services.Diagnostics;

namespace DesktopOrganizer.Services.Updates;

/// <summary>
/// The production <see cref="IUpdateCheckService"/>: a single GET against GitHub's "list releases" REST
/// endpoint (<see cref="UpdateEndpoints.ApiReleasesUrl"/>), the newest release of the selected
/// <see cref="UpdateChannel"/> picked by <see cref="ReleaseChannelSelector"/> and compared against the
/// running build's own version via <see cref="SemVersion"/> precedence (ADR-052). Never downloads or runs
/// anything itself — the output is an <see cref="UpdateCheckResult"/> (with the release's verified-hash
/// installer asset, when it has one, for <see cref="IUpdateInstaller"/>) for <c>AboutViewModel</c> to show.
/// </summary>
/// <remarks>
/// Owns exactly one <see cref="HttpClient"/> for its own lifetime (this type is registered as a DI
/// singleton — see <c>Services/Configuration/DiConfig.cs</c> — and disposed with the root
/// <see cref="IServiceProvider"/>), with a fixed 10-second timeout: this is a "click a button, wait a
/// moment" action, never a background poller (there is no persisted "last checked" state and nothing
/// calls this automatically — release-hardening-1.0.md §G2). Every failure mode — no network, a
/// rate-limited/erroring/oversized/malformed response — is caught here and turned into
/// <see cref="UpdateCheckResult.Failed"/>; nothing propagates as an exception to the caller. Individual
/// releases that cannot be understood (a tag that is not semver, a missing field) are skipped rather than
/// failing the whole check.
/// </remarks>
public sealed class GitHubReleaseUpdateChecker : IUpdateCheckService, IDisposable
{
    /// <summary>
    /// Hard cap on the response body this checker will read (a page of 30 releases with generated notes
    /// is a few hundred KB at most; anything past this is treated as
    /// <see cref="UpdateCheckFailureKind.InvalidResponse"/> rather than buffered in full).
    /// </summary>
    private const int MaxResponseBytes = 2 * 1024 * 1024;

    /// <summary>Largest installer asset this checker will offer for in-place install (the real Setup.exe is ~50 MB).</summary>
    private const long MaxInstallerBytes = 512L * 1024 * 1024;

    /// <summary>The only installer asset names offered for in-place install: no path separators, no surprises.</summary>
    private static readonly Regex InstallerAssetName = new(
        "^DesktopOrganizer-Setup-[0-9A-Za-z.-]+\\.exe$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        TimeSpan.FromMilliseconds(100));

    /// <summary>GitHub's asset digest format: <c>sha256:</c> + 64 hex characters.</summary>
    private static readonly Regex Sha256Digest = new(
        "^sha256:(?<hex>[0-9a-fA-F]{64})$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        TimeSpan.FromMilliseconds(100));

    private readonly HttpClient _httpClient;
    private readonly IAppLog _log;

    /// <summary>
    /// Initializes a new instance of the <see cref="GitHubReleaseUpdateChecker"/> class with a real,
    /// network-facing <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="log">Where a transport-level failure (e.g. an <see cref="HttpRequestException"/>) is recorded.</param>
    public GitHubReleaseUpdateChecker(IAppLog log)
        : this(new HttpClient(), log)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GitHubReleaseUpdateChecker"/> class over a
    /// caller-supplied <see cref="HttpMessageHandler"/> instead of the real network stack.
    /// </summary>
    /// <remarks>Test-only seam: lets a test route requests through a fake handler returning canned responses.</remarks>
    /// <param name="handler">The message handler to route requests through.</param>
    /// <param name="log">See the public constructor.</param>
    internal GitHubReleaseUpdateChecker(HttpMessageHandler handler, IAppLog log)
        : this(new HttpClient(handler), log)
    {
    }

    private GitHubReleaseUpdateChecker(HttpClient httpClient, IAppLog log)
    {
        _httpClient = httpClient;
        _log = log ?? throw new ArgumentNullException(nameof(log));

        _httpClient.Timeout = TimeSpan.FromSeconds(10);
        _httpClient.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("DesktopOrganizer", AppVersionInfo.Display));
        _httpClient.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    /// <inheritdoc/>
    public async Task<UpdateCheckResult> CheckForUpdatesAsync(UpdateChannel channel, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _httpClient
                .GetAsync(UpdateEndpoints.ApiReleasesUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
                return UpdateCheckResult.NoReleases();

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                return UpdateCheckResult.Failed(UpdateCheckFailureKind.RateLimited);

            if (!response.IsSuccessStatusCode)
                return UpdateCheckResult.Failed(UpdateCheckFailureKind.Unexpected);

            return await ParseSuccessResponseAsync(response, channel, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient.Timeout surfaces as an OperationCanceledException tied to an internal token —
            // distinguished here from the CALLER's own cancellationToken firing, which is left to
            // propagate as a normal cancellation rather than being reported as a "Failed" result.
            return UpdateCheckResult.Failed(UpdateCheckFailureKind.Timeout);
        }
        catch (HttpRequestException ex)
        {
            _log.Error("GitHubReleaseUpdateChecker", "CheckFailed", ex);
            return UpdateCheckResult.Failed(UpdateCheckFailureKind.Network);
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _httpClient.Dispose();

    /// <summary>
    /// Reads <paramref name="stream"/> fully, refusing to buffer more than <paramref name="maxBytes"/>.
    /// </summary>
    /// <param name="stream">The response body stream.</param>
    /// <param name="maxBytes">The cap — reached even one byte over returns <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The full body, or <see langword="null"/> if it exceeded <paramref name="maxBytes"/>.</returns>
    private static async Task<byte[]?> ReadLimitedAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];

        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > maxBytes) return null;
        }

        return buffer.ToArray();
    }

    private static UpdateCheckResult Evaluate(JsonElement root, UpdateChannel channel)
    {
        if (root.ValueKind != JsonValueKind.Array)
            return UpdateCheckResult.Failed(UpdateCheckFailureKind.InvalidResponse);

        if (!SemVersion.TryParse(AppVersionInfo.Display, out var current) || current is null)
        {
            // The running build's own informational version is unparsable (e.g. a dev/local build)
            // — this checker cannot compare against "unknown", so it reports Unexpected rather than
            // guessing.
            return UpdateCheckResult.Failed(UpdateCheckFailureKind.Unexpected);
        }

        var candidates = new List<ReleaseCandidate>();
        foreach (var release in root.EnumerateArray())
        {
            if (TryReadRelease(release) is { } candidate) candidates.Add(candidate);
        }

        return ReleaseChannelSelector.Select(candidates, current, channel);
    }

    /// <summary>Reads one element of the releases array; <see langword="null"/> for a draft or anything unusable.</summary>
    private static ReleaseCandidate? TryReadRelease(JsonElement release)
    {
        if (release.ValueKind != JsonValueKind.Object) return null;
        if (GetBoolean(release, "draft")) return null;

        if (!SemVersion.TryParse(GetString(release, "tag_name"), out var version) || version is null)
            return null;

        var isPrerelease = GetBoolean(release, "prerelease") || version.Prerelease is not null;
        var releaseUrl = UpdateEndpoints.TryGetTrustedReleaseUrl(GetString(release, "html_url")) ?? UpdateEndpoints.ReleasesUrl;
        return new ReleaseCandidate(version, isPrerelease, releaseUrl, TryReadInstaller(release, ReleaseChannelSelector.Display(version)));
    }

    /// <summary>
    /// Finds the release's installer asset: a <c>DesktopOrganizer-Setup-*.exe</c> that is fully uploaded,
    /// has a plausible size, a <c>browser_download_url</c> in this repository and a <c>sha256:</c> digest.
    /// A release without one is still offered, with only its release page.
    /// </summary>
    private static UpdatePackage? TryReadInstaller(JsonElement release, string version)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;

            var name = GetString(asset, "name");
            if (name is null || !InstallerAssetName.IsMatch(name)) continue;

            var state = GetString(asset, "state");
            if (state is not null && !string.Equals(state, "uploaded", StringComparison.Ordinal)) continue;

            var downloadUrl = UpdateEndpoints.TryGetTrustedDownloadUrl(GetString(asset, "browser_download_url"));
            if (downloadUrl is null) continue;

            var digest = Sha256Digest.Match(GetString(asset, "digest") ?? string.Empty);
            if (!digest.Success) continue;

            if (!asset.TryGetProperty("size", out var sizeElement) ||
                sizeElement.ValueKind != JsonValueKind.Number ||
                !sizeElement.TryGetInt64(out var size) ||
                size <= 0 || size > MaxInstallerBytes)
            {
                continue;
            }

            return new UpdatePackage(version, name, downloadUrl, digest.Groups["hex"].Value.ToLowerInvariant(), size);
        }

        return null;
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool GetBoolean(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.True;

    private static UpdateCheckResult ParseBody(byte[] body, UpdateChannel channel)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return UpdateCheckResult.Failed(UpdateCheckFailureKind.InvalidResponse);
        }

        using (document)
        {
            return Evaluate(document.RootElement, channel);
        }
    }

    private async Task<UpdateCheckResult> ParseSuccessResponseAsync(HttpResponseMessage response, UpdateChannel channel, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is > MaxResponseBytes)
            return UpdateCheckResult.Failed(UpdateCheckFailureKind.InvalidResponse);

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var body = await ReadLimitedAsync(stream, MaxResponseBytes, cancellationToken).ConfigureAwait(false);
            if (body is null) return UpdateCheckResult.Failed(UpdateCheckFailureKind.InvalidResponse);

            return ParseBody(body, channel);
        }
    }
}
