namespace DesktopOrganizer.Services.Abstractions;

/// <summary>
/// Why <see cref="IUpdateInstaller.DownloadAsync"/> did not produce a verified installer.
/// </summary>
public enum UpdateDownloadFailureKind
{
    /// <summary>Not applicable — the download succeeded.</summary>
    None,

    /// <summary>The file could not be fetched (DNS/TLS/connection failure or a non-success HTTP status).</summary>
    Network,

    /// <summary>The download did not complete in time.</summary>
    Timeout,

    /// <summary>The downloaded bytes did not match the size or SHA-256 GitHub published for the asset. The file was deleted.</summary>
    VerificationFailed,

    /// <summary>The file could not be written to the local download folder.</summary>
    Storage,

    /// <summary>Anything else (an unexpected exception the downloader did not anticipate).</summary>
    Unexpected,
}

/// <summary>
/// Result of <see cref="IUpdateInstaller.DownloadAsync"/>.
/// </summary>
/// <param name="InstallerPath">Full path of the verified installer on success; <see langword="null"/> otherwise.</param>
/// <param name="FailureKind">Why the download failed; <see cref="UpdateDownloadFailureKind.None"/> on success.</param>
public sealed record UpdateDownloadResult(string? InstallerPath, UpdateDownloadFailureKind FailureKind)
{
    /// <summary>Gets a value indicating whether a verified installer is available at <see cref="InstallerPath"/>.</summary>
    public bool Succeeded => InstallerPath is not null && FailureKind == UpdateDownloadFailureKind.None;

    /// <summary>The installer was downloaded and verified.</summary>
    /// <param name="installerPath">See <see cref="InstallerPath"/>.</param>
    public static UpdateDownloadResult Success(string installerPath) => new(installerPath, UpdateDownloadFailureKind.None);

    /// <summary>The download failed.</summary>
    /// <param name="kind">See <see cref="FailureKind"/>.</param>
    public static UpdateDownloadResult Failed(UpdateDownloadFailureKind kind) => new(InstallerPath: null, kind);
}

/// <summary>
/// One-click in-place update (ADR-052): downloads the installer of an offered release, verifies it
/// against the SHA-256 GitHub published for it, and starts it silently. The installer itself closes the
/// running app gracefully (its shutdown-request event) and starts it again after a silent install, so the
/// caller has nothing else to do after <see cref="LaunchInstaller"/> returns <see langword="true"/>.
/// Implementations must never throw from <see cref="DownloadAsync"/> except for the caller's own
/// cancellation.
/// </summary>
public interface IUpdateInstaller
{
    /// <summary>
    /// Downloads <paramref name="package"/> to a per-user temporary folder and verifies its size and
    /// SHA-256. A file that fails verification is deleted and never returned.
    /// </summary>
    /// <param name="package">The installer to fetch.</param>
    /// <param name="progress">Receives the fraction downloaded, 0..1; may be <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the download; a partial file is deleted.</param>
    /// <returns>The verified installer's path, or why there is none.</returns>
    Task<UpdateDownloadResult> DownloadAsync(UpdatePackage package, IProgress<double>? progress, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a verified installer silently (<c>/VERYSILENT /SUPPRESSMSGBOXES /NORESTART</c>).
    /// </summary>
    /// <param name="installerPath">A path returned by <see cref="DownloadAsync"/>.</param>
    /// <returns><see langword="true"/> if the installer process was started.</returns>
    bool LaunchInstaller(string installerPath);
}
