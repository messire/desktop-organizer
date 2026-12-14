using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Services.Diagnostics;
using DesktopOrganizer.Services.Updates;

namespace DesktopOrganizer.Tests.Unit.Services;

/// <summary>
/// Unit tests for <see cref="GitHubUpdateInstaller"/> (ADR-052) against a fake
/// <see cref="HttpMessageHandler"/> and a scratch folder: only a file whose size and SHA-256 match is
/// ever kept, a failed or untrusted download leaves nothing runnable behind, and the installer is started
/// silently and only from the download folder.
/// </summary>
[Trait(UnitTests, "DesktopOrganizer.Services")]
public sealed class GitHubUpdateInstallerTests : IDisposable
{
    private const string FileName = "DesktopOrganizer-Setup-9.9.9.exe";
    private const string DownloadUrl = "https://github.com/messire/desktop-organizer/releases/download/v9.9.9/" + FileName;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "DesktopOrganizerTests", Guid.NewGuid().ToString("N"));
    private readonly byte[] _payload = Enumerable.Range(0, 200_000).Select(i => (byte)(i % 251)).ToArray();
    private readonly List<ProcessStartInfo> _started = [];

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    /// <summary>Verifies that matching bytes are kept under the asset's own name and progress reaches 100%.</summary>
    [Fact]
    public async Task DownloadAsync_HashAndSizeMatch_ReturnsVerifiedFile()
    {
        using var sut = BuildSut(Respond(_payload));
        var reports = new List<double>();

        var result = await sut.DownloadAsync(Package(), new SynchronousProgress(reports.Add));

        Assert.True(result.Succeeded);
        Assert.Equal(Path.Combine(_directory, FileName), result.InstallerPath);
        Assert.Equal(_payload, File.ReadAllBytes(result.InstallerPath!));
        Assert.False(File.Exists(result.InstallerPath + ".partial"));
        Assert.Equal(1.0, reports[^1], 3);
    }

    /// <summary>Verifies that a hash mismatch deletes everything and reports a failed verification.</summary>
    [Fact]
    public async Task DownloadAsync_HashMismatch_DeletesFileAndFails()
    {
        using var sut = BuildSut(Respond(_payload));

        var result = await sut.DownloadAsync(Package() with { Sha256 = new string('0', 64) }, progress: null);

        Assert.Equal(UpdateDownloadFailureKind.VerificationFailed, result.FailureKind);
        Assert.Null(result.InstallerPath);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    /// <summary>Verifies that more or fewer bytes than GitHub announced fail verification.</summary>
    /// <param name="delta">How many bytes the served file differs from the announced size.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task DownloadAsync_SizeMismatch_Fails(int delta)
    {
        using var sut = BuildSut(Respond(_payload, sendContentLength: false));

        var result = await sut.DownloadAsync(Package() with { Size = _payload.Length + delta }, progress: null);

        Assert.Equal(UpdateDownloadFailureKind.VerificationFailed, result.FailureKind);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    /// <summary>Verifies that an HTTP error is a network failure and leaves no file.</summary>
    [Fact]
    public async Task DownloadAsync_HttpError_ReturnsNetworkFailure()
    {
        using var sut = BuildSut(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var result = await sut.DownloadAsync(Package(), progress: null);

        Assert.Equal(UpdateDownloadFailureKind.Network, result.FailureKind);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    /// <summary>Verifies that a transport exception is a network failure, never a thrown exception.</summary>
    [Fact]
    public async Task DownloadAsync_TransportException_ReturnsNetworkFailure()
    {
        using var sut = BuildSut(_ => throw new HttpRequestException("offline"));

        var result = await sut.DownloadAsync(Package(), progress: null);

        Assert.Equal(UpdateDownloadFailureKind.Network, result.FailureKind);
    }

    /// <summary>Verifies that an untrusted URL or a file name with a path in it is refused before any request.</summary>
    /// <param name="url">The package's download URL.</param>
    /// <param name="name">The package's file name.</param>
    [Theory]
    [InlineData("https://evil.example/" + FileName, FileName)]
    [InlineData(DownloadUrl, "..\\" + FileName)]
    [InlineData(DownloadUrl, "DesktopOrganizer-Setup-9.9.9.bat")]
    public async Task DownloadAsync_UntrustedPackage_IsRefusedWithoutRequest(string url, string name)
    {
        var requests = 0;
        using var sut = BuildSut(_ =>
        {
            requests++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_payload) };
        });

        var result = await sut.DownloadAsync(Package() with { DownloadUrl = url, FileName = name }, progress: null);

        Assert.Equal(UpdateDownloadFailureKind.VerificationFailed, result.FailureKind);
        Assert.Equal(0, requests);
    }

    /// <summary>Verifies that a server stalling in the middle of the body hits the whole-download deadline instead of hanging.</summary>
    [Fact]
    public async Task DownloadAsync_BodyStalls_ReturnsTimeoutAndLeavesNoFile()
    {
        using var sut = new GitHubUpdateInstaller(
            new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) }),
            NullAppLog.Instance,
            _directory,
            _ => true,
            TimeSpan.FromMilliseconds(200));

        var result = await sut.DownloadAsync(Package(), progress: null);

        Assert.Equal(UpdateDownloadFailureKind.Timeout, result.FailureKind);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    /// <summary>Verifies that the caller's own cancellation propagates and removes the partial file.</summary>
    [Fact]
    public async Task DownloadAsync_CallerCancels_ThrowsAndLeavesNoFile()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        using var sut = BuildSut(Respond(_payload));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.DownloadAsync(Package(), null, cts.Token));

        Assert.True(!Directory.Exists(_directory) || Directory.GetFiles(_directory).Length == 0);
    }

    /// <summary>Verifies that a downloaded installer is started silently, from its own folder.</summary>
    [Fact]
    public async Task LaunchInstaller_DownloadedFile_StartsSilently()
    {
        using var sut = BuildSut(Respond(_payload));
        var download = await sut.DownloadAsync(Package(), progress: null);

        var launched = sut.LaunchInstaller(download.InstallerPath!);

        Assert.True(launched);
        var startInfo = Assert.Single(_started);
        Assert.Equal(download.InstallerPath, startInfo.FileName);
        Assert.Equal(GitHubUpdateInstaller.SilentInstallArguments, startInfo.Arguments);
        Assert.Contains("/VERYSILENT", startInfo.Arguments, StringComparison.Ordinal);
        Assert.Contains("/SUPPRESSMSGBOXES", startInfo.Arguments, StringComparison.Ordinal);
    }

    /// <summary>Verifies that a file outside the download folder is never started.</summary>
    [Fact]
    public void LaunchInstaller_FileOutsideDownloadFolder_IsRefused()
    {
        using var sut = BuildSut(Respond(_payload));
        var outside = Path.Combine(Path.GetTempPath(), FileName);

        Assert.False(sut.LaunchInstaller(outside));
        Assert.Empty(_started);
    }

    private static UpdatePackage PackageFor(byte[] payload) => new(
        "9.9.9",
        FileName,
        DownloadUrl,
        Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant(),
        payload.Length);

    private static Func<HttpRequestMessage, HttpResponseMessage> Respond(byte[] payload, bool sendContentLength = true) => _ =>
    {
        HttpContent content = sendContentLength
            ? new ByteArrayContent(payload)
            : new StreamContent(new NonSeekableStream(payload));
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    };

    private UpdatePackage Package() => PackageFor(_payload);

    private GitHubUpdateInstaller BuildSut(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        new(new FakeHandler(responder), NullAppLog.Instance, _directory, startInfo =>
        {
            _started.Add(startInfo);
            return true;
        });

    /// <summary>Routes every request to a canned responder.</summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_responder(request));
        }
    }

    /// <summary>A <see cref="IProgress{T}"/> that reports inline (the BCL's <see cref="Progress{T}"/> posts asynchronously).</summary>
    private sealed class SynchronousProgress : IProgress<double>
    {
        private readonly Action<double> _report;

        public SynchronousProgress(Action<double> report) => _report = report;

        public void Report(double value) => _report(value);
    }

    /// <summary>A body that never yields a byte until the read is cancelled.</summary>
    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A body without a known length, so the size check has to count the bytes itself.</summary>
    private sealed class NonSeekableStream : MemoryStream
    {
        public NonSeekableStream(byte[] payload)
            : base(payload)
        {
        }

        public override bool CanSeek => false;
    }
}
