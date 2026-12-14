using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Services.Diagnostics;

namespace DesktopOrganizer.Services.Updates;

/// <summary>
/// The production <see cref="IUpdateInstaller"/> (ADR-052): streams a release's installer asset into
/// <c>%TEMP%\DesktopOrganizer\Updates</c>, hashing it on the fly, and keeps it only when both its size and
/// its SHA-256 match what GitHub published for the asset. A verified installer is then started silently;
/// the Inno Setup script closes the running app through its shutdown-request event and starts it again
/// after a silent install (<c>installer/DesktopOrganizer.iss</c>, <c>CurStepChanged</c>), so a rollback
/// from Preview to Stable is the same operation as an upgrade.
/// </summary>
/// <remarks>
/// The file is written as <c>&lt;name&gt;.partial</c> and renamed only after verification, so a crash or
/// a cancelled download never leaves a runnable but unverified <c>.exe</c> behind. Owns one
/// <see cref="HttpClient"/> for its lifetime (DI singleton, disposed with the root provider).
/// </remarks>
public sealed class GitHubUpdateInstaller : IUpdateInstaller, IDisposable
{
    /// <summary>Command-line switches for an unattended Inno Setup run (see <c>installer/README.md</c>).</summary>
    internal const string SilentInstallArguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-";

    private const string PartialSuffix = ".partial";

    /// <summary>
    /// Production whole-download deadline: request, headers AND the body stream. <see cref="HttpClient.Timeout"/>
    /// alone would not do, since with <see cref="HttpCompletionOption.ResponseHeadersRead"/> it stops at
    /// the headers and a server stalling mid-body would hang the download forever.
    /// </summary>
    private static readonly TimeSpan DefaultDownloadTimeout = TimeSpan.FromMinutes(15);

    private readonly HttpClient _httpClient;
    private readonly IAppLog _log;
    private readonly string _downloadDirectory;
    private readonly Func<ProcessStartInfo, bool> _startProcess;
    private readonly TimeSpan _downloadTimeout;

    /// <summary>
    /// Initializes a new instance of the <see cref="GitHubUpdateInstaller"/> class over the real network
    /// and the per-user temporary folder.
    /// </summary>
    /// <param name="log">Where download and launch failures are recorded.</param>
    public GitHubUpdateInstaller(IAppLog log)
        : this(new HttpClient(), log, DefaultDownloadDirectory(), StartProcess, DefaultDownloadTimeout)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GitHubUpdateInstaller"/> class over caller-supplied
    /// collaborators.
    /// </summary>
    /// <remarks>Test-only seam: a fake handler, a scratch folder, and a process starter that records instead of running.</remarks>
    /// <param name="handler">The message handler to route requests through.</param>
    /// <param name="log">See the public constructor.</param>
    /// <param name="downloadDirectory">Folder the installer is written to.</param>
    /// <param name="startProcess">Starts a process; returns whether it started.</param>
    /// <param name="downloadTimeout">Whole-download deadline; <see langword="null"/> for the production 15 minutes.</param>
    internal GitHubUpdateInstaller(HttpMessageHandler handler, IAppLog log, string downloadDirectory, Func<ProcessStartInfo, bool> startProcess, TimeSpan? downloadTimeout = null)
        : this(new HttpClient(handler), log, downloadDirectory, startProcess, downloadTimeout ?? DefaultDownloadTimeout)
    {
    }

    private GitHubUpdateInstaller(HttpClient httpClient, IAppLog log, string downloadDirectory, Func<ProcessStartInfo, bool> startProcess, TimeSpan downloadTimeout)
    {
        _downloadTimeout = downloadTimeout;
        _httpClient = httpClient;
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _downloadDirectory = downloadDirectory ?? throw new ArgumentNullException(nameof(downloadDirectory));
        _startProcess = startProcess ?? throw new ArgumentNullException(nameof(startProcess));

        // The deadline is _downloadTimeout, applied to the whole download through a token (see there).
        _httpClient.Timeout = Timeout.InfiniteTimeSpan;
        _httpClient.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("DesktopOrganizer", AppVersionInfo.Display));
    }

    /// <inheritdoc/>
    public async Task<UpdateDownloadResult> DownloadAsync(UpdatePackage package, IProgress<double>? progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);

        // Defense in depth: the checker already validated both, but this type is the one writing a file.
        if (UpdateEndpoints.TryGetTrustedDownloadUrl(package.DownloadUrl) is not { } url ||
            Path.GetFileName(package.FileName) != package.FileName ||
            !package.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return UpdateDownloadResult.Failed(UpdateDownloadFailureKind.VerificationFailed);
        }

        var finalPath = Path.Combine(_downloadDirectory, package.FileName);
        var partialPath = finalPath + PartialSuffix;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_downloadTimeout);

        try
        {
            Directory.CreateDirectory(_downloadDirectory);
            DeleteIfExists(partialPath);
            DeleteIfExists(finalPath);

            var outcome = await DownloadToFileAsync(url, partialPath, package, progress, deadline.Token).ConfigureAwait(false);
            if (outcome != UpdateDownloadFailureKind.None)
            {
                DeleteIfExists(partialPath);
                return UpdateDownloadResult.Failed(outcome);
            }

            File.Move(partialPath, finalPath, overwrite: true);
            return UpdateDownloadResult.Success(finalPath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryDeleteQuietly(partialPath);
            throw;
        }
        catch (OperationCanceledException)
        {
            TryDeleteQuietly(partialPath);
            return UpdateDownloadResult.Failed(UpdateDownloadFailureKind.Timeout);
        }
        catch (HttpRequestException ex)
        {
            _log.Error("GitHubUpdateInstaller", "DownloadFailed", ex);
            TryDeleteQuietly(partialPath);
            return UpdateDownloadResult.Failed(UpdateDownloadFailureKind.Network);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error("GitHubUpdateInstaller", "WriteFailed", ex);
            TryDeleteQuietly(partialPath);
            return UpdateDownloadResult.Failed(UpdateDownloadFailureKind.Storage);
        }
    }

    /// <inheritdoc/>
    public bool LaunchInstaller(string installerPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(installerPath);

        var fullPath = Path.GetFullPath(installerPath);
        var directory = Path.GetFullPath(_downloadDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(directory, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
        {
            _log.Warn("GitHubUpdateInstaller", "LaunchRefused", new KeyValuePair<string, object?>("path", fullPath));
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo(fullPath)
            {
                Arguments = SilentInstallArguments,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(fullPath) ?? string.Empty,
            };
            return _startProcess(startInfo);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            _log.Error("GitHubUpdateInstaller", "LaunchFailed", ex);
            return false;
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _httpClient.Dispose();

    private static string DefaultDownloadDirectory() =>
        Path.Combine(Path.GetTempPath(), "DesktopOrganizer", "Updates");

    private static bool StartProcess(ProcessStartInfo startInfo)
    {
        using var process = Process.Start(startInfo);
        return process is not null;
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    private static async Task<UpdateDownloadFailureKind> CopyAndHashAsync(
        Stream source,
        Stream destination,
        UpdatePackage package,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        var lastReported = -1;

        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > package.Size) return UpdateDownloadFailureKind.VerificationFailed;

            hash.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);

            var percent = (int)(total * 100 / package.Size);
            if (percent != lastReported)
            {
                lastReported = percent;
                progress?.Report(total / (double)package.Size);
            }
        }

        if (total != package.Size) return UpdateDownloadFailureKind.VerificationFailed;

        var actual = Convert.ToHexString(hash.GetHashAndReset());
        return string.Equals(actual, package.Sha256, StringComparison.OrdinalIgnoreCase)
            ? UpdateDownloadFailureKind.None
            : UpdateDownloadFailureKind.VerificationFailed;
    }

    private async Task<UpdateDownloadFailureKind> DownloadToFileAsync(
        string url,
        string partialPath,
        UpdatePackage package,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            _log.Warn(
                "GitHubUpdateInstaller",
                "DownloadStatus",
                new KeyValuePair<string, object?>("status", (int)response.StatusCode),
                new KeyValuePair<string, object?>("file", package.FileName));
            return UpdateDownloadFailureKind.Network;
        }

        if (response.Content.Headers.ContentLength is { } length && length != package.Size)
            return UpdateDownloadFailureKind.VerificationFailed;

        var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (source.ConfigureAwait(false))
        {
            var destination = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await using (destination.ConfigureAwait(false))
            {
                return await CopyAndHashAsync(source, destination, package, progress, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void TryDeleteQuietly(string path)
    {
        try
        {
            DeleteIfExists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error("GitHubUpdateInstaller", "CleanupFailed", ex);
        }
    }
}
