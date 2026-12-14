using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Services.Updates;
using DesktopOrganizer.Tests.Helpers;
using DesktopOrganizer.UI.Services;
using DesktopOrganizer.UI.ViewModels;
using Moq;

namespace DesktopOrganizer.Tests.Unit.ViewModels;

/// <summary>
/// Unit tests for <see cref="AboutViewModel"/> (release-hardening-1.0.md §G2): the "Check for updates"
/// command's busy state, its status text for every <see cref="UpdateCheckStatus"/>, the hot language
/// switch, and that every link command opens exactly the constant URL/folder it should — never anything
/// derived from user/network input.
/// </summary>
[Trait(UnitTests, "DesktopOrganizer.UI")]
public class AboutViewModelTests
{
    private const string ReleaseUrl = "https://github.com/messire/desktop-organizer/releases/tag/v1.3.0";

    private readonly Mock<IUpdateCheckService> _updateCheckServiceMock = new(MockBehavior.Strict);
    private readonly Mock<IExternalLinkLauncher> _linkLauncherMock = new(MockBehavior.Strict);
    private readonly Mock<IUpdateInstaller> _updateInstallerMock = new(MockBehavior.Strict);
    private readonly Mock<IAppSettings> _appSettings = new();

    /// <summary>Initializes a new instance of the <see cref="AboutViewModelTests"/> class with a Stable-channel settings stub that remembers writes.</summary>
    public AboutViewModelTests()
    {
        _appSettings.SetupProperty(s => s.UpdateChannel, "Stable");
    }

    /// <summary>
    /// Verifies that <see cref="AboutViewModel.IsChecking"/> is <see langword="true"/> for the whole
    /// duration of a check and flips back to <see langword="false"/> only once it completes.
    /// </summary>
    [Fact]
    public async Task CheckForUpdatesAsync_WhileInFlight_IsCheckingIsTrueUntilItCompletes()
    {
        var tcs = new TaskCompletionSource<UpdateCheckResult>();
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>())).Returns(tcs.Task);
        var sut = BuildSut();

        var checkTask = sut.CheckForUpdatesAsync();

        Assert.True(sut.IsChecking);

        tcs.SetResult(UpdateCheckResult.UpToDate());
        await checkTask;

        Assert.False(sut.IsChecking);
    }

    /// <summary>
    /// Verifies that <see cref="AboutViewModel.CheckForUpdatesCommand"/> actually drives a real check —
    /// the command wraps <see cref="AboutViewModel.CheckForUpdatesAsync"/>, tested directly by every other
    /// test in this class.
    /// </summary>
    [Fact]
    public void CheckForUpdatesCommand_Execute_RunsTheCheck()
    {
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.UpToDate());
        var sut = BuildSut();

        // Moq's ReturnsAsync hands back an already-completed Task, so the fire-and-forget command's
        // async chain runs to completion synchronously here (no real I/O to suspend on) — no polling
        // needed to observe the result.
        sut.CheckForUpdatesCommand.Execute(null);

        Assert.Equal("You're up to date.", sut.StatusText);
        Assert.False(sut.IsChecking);
    }

    /// <summary>
    /// Verifies that a second call while the first is still in flight is a guarded no-op — it must
    /// return immediately rather than starting (or waiting for) a second underlying check.
    /// </summary>
    [Fact]
    public async Task CheckForUpdatesAsync_SecondCallWhileFirstInFlight_IsIgnored()
    {
        var tcs = new TaskCompletionSource<UpdateCheckResult>();
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>())).Returns(tcs.Task);
        var sut = BuildSut();

        var firstCall = sut.CheckForUpdatesAsync();
        await sut.CheckForUpdatesAsync(); // guarded no-op — must return immediately, not hang

        tcs.SetResult(UpdateCheckResult.UpToDate());
        await firstCall;

        _updateCheckServiceMock.Verify(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>Verifies the <see cref="UpdateCheckStatus.UpToDate"/> status text.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_UpToDate_SetsUpToDateStatusText()
    {
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.UpToDate());
        var sut = BuildSut();

        await sut.CheckForUpdatesAsync();

        Assert.Equal("You're up to date.", sut.StatusText);
        Assert.False(sut.HasReleaseLink);
    }

    /// <summary>
    /// Verifies the <see cref="UpdateCheckStatus.UpdateAvailable"/> status text (version interpolated
    /// into the <c>_Format</c> key) and that <see cref="AboutViewModel.HasReleaseLink"/> turns on.
    /// </summary>
    [Fact]
    public async Task CheckForUpdatesAsync_UpdateAvailable_SetsFormattedStatusTextAndReleaseLink()
    {
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.UpdateAvailable("1.3.0", "https://github.com/messire/desktop-organizer/releases/tag/v1.3.0"));
        var sut = BuildSut();

        await sut.CheckForUpdatesAsync();

        Assert.Equal("Update available: 1.3.0", sut.StatusText);
        Assert.True(sut.HasReleaseLink);
    }

    /// <summary>Verifies the <see cref="UpdateCheckStatus.NoReleases"/> status text.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_NoReleases_SetsNoReleasesStatusText()
    {
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.NoReleases());
        var sut = BuildSut();

        await sut.CheckForUpdatesAsync();

        Assert.Equal("No releases have been published yet.", sut.StatusText);
        Assert.False(sut.HasReleaseLink);
    }

    /// <summary>Verifies that every <see cref="UpdateCheckFailureKind"/> produces its own reason text inside the shared <c>Failed_Format</c> message.</summary>
    /// <param name="kind">The failure kind under test.</param>
    /// <param name="expectedStatusText">The exact English status text <paramref name="kind"/> must produce.</param>
    [Theory]
    [InlineData(UpdateCheckFailureKind.Network, "Couldn't check for updates: network problem")]
    [InlineData(UpdateCheckFailureKind.Timeout, "Couldn't check for updates: the request timed out")]
    [InlineData(UpdateCheckFailureKind.RateLimited, "Couldn't check for updates: GitHub rate limit reached")]
    [InlineData(UpdateCheckFailureKind.InvalidResponse, "Couldn't check for updates: unexpected response from GitHub")]
    [InlineData(UpdateCheckFailureKind.Unexpected, "Couldn't check for updates: unknown error")]
    public async Task CheckForUpdatesAsync_Failed_SetsReasonSpecificStatusText(UpdateCheckFailureKind kind, string expectedStatusText)
    {
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.Failed(kind));
        var sut = BuildSut();

        await sut.CheckForUpdatesAsync();

        Assert.Equal(expectedStatusText, sut.StatusText);
        Assert.False(sut.HasReleaseLink);
    }

    /// <summary>
    /// Verifies that <see cref="AboutViewModel.StatusText"/> is re-translated in place on a later hot
    /// language switch (<see cref="ILocalizationService.CultureChanged"/>) — it must not stay frozen in
    /// whatever language was active when the check completed.
    /// </summary>
    [Fact]
    public async Task CheckForUpdatesAsync_HotLanguageSwitch_ReTranslatesStatusText()
    {
        var localization = TestLocalization.English;
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.UpToDate());
        var sut = new AboutViewModel(_updateCheckServiceMock.Object, _updateInstallerMock.Object, _appSettings.Object, _linkLauncherMock.Object, localization, Mock.Of<IAppPackageContext>());

        await sut.CheckForUpdatesAsync();
        Assert.Equal("You're up to date.", sut.StatusText);

        localization.ApplyLanguage("ru");

        Assert.Equal("У вас установлена последняя версия.", sut.StatusText);
    }

    /// <summary>Verifies that <see cref="AboutViewModel.OpenReleaseCommand"/> has nowhere to go before any check has completed.</summary>
    [Fact]
    public void OpenReleaseCommand_BeforeAnyUpdateAvailableResult_CannotExecute()
    {
        var sut = BuildSut();

        Assert.False(sut.OpenReleaseCommand.CanExecute(null));
    }

    /// <summary>
    /// Verifies that <see cref="AboutViewModel.OpenReleaseCommand"/> opens exactly the
    /// <see cref="UpdateCheckResult.ReleaseUrl"/> the most recent check returned — never a derived or
    /// reconstructed URL.
    /// </summary>
    [Fact]
    public async Task OpenReleaseCommand_AfterUpdateAvailable_OpensExactReleaseUrl()
    {
        const string releaseUrl = "https://github.com/messire/desktop-organizer/releases/tag/v1.3.0";
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.UpdateAvailable("1.3.0", releaseUrl));
        _linkLauncherMock.Setup(l => l.OpenUrl(releaseUrl));
        var sut = BuildSut();
        await sut.CheckForUpdatesAsync();

        sut.OpenReleaseCommand.Execute(null);

        _linkLauncherMock.Verify(l => l.OpenUrl(releaseUrl), Times.Once);
    }

    /// <summary>Verifies that <see cref="AboutViewModel.OpenProjectPageCommand"/> opens exactly <see cref="UpdateEndpoints.ProjectPageUrl"/>.</summary>
    [Fact]
    public void OpenProjectPageCommand_OpensProjectPageUrl()
    {
        _linkLauncherMock.Setup(l => l.OpenUrl(UpdateEndpoints.ProjectPageUrl));
        var sut = BuildSut();

        sut.OpenProjectPageCommand.Execute(null);

        _linkLauncherMock.Verify(l => l.OpenUrl(UpdateEndpoints.ProjectPageUrl), Times.Once);
    }

    /// <summary>Verifies that <see cref="AboutViewModel.ReportProblemCommand"/> opens exactly <see cref="UpdateEndpoints.SupportUrl"/> (not the private repository's issue tracker).</summary>
    [Fact]
    public void ReportProblemCommand_OpensSupportUrl()
    {
        _linkLauncherMock.Setup(l => l.OpenUrl(UpdateEndpoints.SupportUrl));
        var sut = BuildSut();

        sut.ReportProblemCommand.Execute(null);

        _linkLauncherMock.Verify(l => l.OpenUrl(UpdateEndpoints.SupportUrl), Times.Once);
        _linkLauncherMock.Verify(l => l.OpenUrl(UpdateEndpoints.IssuesUrl), Times.Never);
    }

    /// <summary>Verifies the update check exists outside package identity (Inno channel, developer run).</summary>
    [Fact]
    public void IsUpdateCheckAvailable_WithoutPackageIdentity_IsTrue()
    {
        var sut = BuildSut(isPackaged: false);

        Assert.True(sut.IsUpdateCheckAvailable);
    }

    /// <summary>Verifies the update check is unavailable under package identity (Microsoft Store delivers updates).</summary>
    [Fact]
    public void IsUpdateCheckAvailable_WithPackageIdentity_IsFalse()
    {
        var sut = BuildSut(isPackaged: true);

        Assert.False(sut.IsUpdateCheckAvailable);
    }

    /// <summary>
    /// Verifies that under package identity <see cref="AboutViewModel.CheckForUpdatesAsync"/> returns at once:
    /// no network call (the strict <see cref="IUpdateCheckService"/> mock would throw on any call), no busy state, no status text.
    /// </summary>
    [Fact]
    public async Task CheckForUpdatesAsync_WithPackageIdentity_DoesNotCallTheUpdateService()
    {
        var sut = BuildSut(isPackaged: true);

        await sut.CheckForUpdatesAsync();

        _updateCheckServiceMock.Verify(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.False(sut.IsChecking);
        Assert.Equal(string.Empty, sut.StatusText);
    }

    /// <summary>Verifies that <see cref="AboutViewModel.OpenLogsFolderCommand"/> opens <see cref="AboutViewModel.LogsFolderPath"/> (the per-user <c>Logs</c> folder) via <see cref="IExternalLinkLauncher.OpenFolder"/>, never <see cref="IExternalLinkLauncher.OpenUrl"/>.</summary>
    [Fact]
    public void OpenLogsFolderCommand_OpensLogsFolderPath()
    {
        _linkLauncherMock.Setup(l => l.OpenFolder(It.IsAny<string>()));
        var sut = BuildSut();

        sut.OpenLogsFolderCommand.Execute(null);

        _linkLauncherMock.Verify(l => l.OpenFolder(sut.LogsFolderPath), Times.Once);
        Assert.EndsWith("Logs", sut.LogsFolderPath, StringComparison.Ordinal);
    }

    /// <summary>Verifies that the persisted channel selects the matching picker entry, and that Stable is first and the fallback.</summary>
    /// <param name="persisted">The raw <c>user.config</c> value.</param>
    /// <param name="expected">The channel the picker must show.</param>
    [Theory]
    [InlineData("Stable", UpdateChannel.Stable)]
    [InlineData("Preview", UpdateChannel.Preview)]
    [InlineData("", UpdateChannel.Stable)]
    [InlineData("Nightly", UpdateChannel.Stable)]
    public void Constructor_SelectsPersistedChannel(string persisted, UpdateChannel expected)
    {
        _appSettings.Object.UpdateChannel = persisted;

        var sut = BuildSut();

        Assert.Equal(expected, sut.SelectedChannelOption.Channel);
        Assert.Equal(new[] { UpdateChannel.Stable, UpdateChannel.Preview }, sut.ChannelOptions.Select(o => o.Channel));
        Assert.Equal(new[] { "Stable", "Preview" }, sut.ChannelOptions.Select(o => o.DisplayName));
    }

    /// <summary>Verifies that picking a channel persists it at once and clears the previous channel's result.</summary>
    [Fact]
    public async Task SelectedChannelOption_Set_PersistsAndClearsPreviousResult()
    {
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(UpdateChannel.Stable, It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.UpdateAvailable("1.3.0", ReleaseUrl, Package("1.3.0")));
        var sut = BuildSut();
        await sut.CheckForUpdatesAsync();
        Assert.True(sut.CanInstall);

        sut.SelectedChannelOption = sut.ChannelOptions[1];

        Assert.Equal("Preview", _appSettings.Object.UpdateChannel);
        _appSettings.Verify(s => s.Save(), Times.Once);
        Assert.Equal(string.Empty, sut.StatusText);
        Assert.False(sut.HasReleaseLink);
        Assert.False(sut.CanInstall);
    }

    /// <summary>Verifies that the check asks for the selected channel's releases.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_PreviewSelected_ChecksPreviewChannel()
    {
        _appSettings.Object.UpdateChannel = "Preview";
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(UpdateChannel.Preview, It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.UpToDate());
        var sut = BuildSut();

        await sut.CheckForUpdatesAsync();

        _updateCheckServiceMock.Verify(s => s.CheckForUpdatesAsync(UpdateChannel.Preview, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>Verifies the rollback status text, the rollback button caption and that install is offered.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_RollbackAvailable_OffersRollback()
    {
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.RollbackAvailable("1.0.1", ReleaseUrl, Package("1.0.1")));
        var sut = BuildSut();

        await sut.CheckForUpdatesAsync();

        Assert.StartsWith("Stable version 1.0.1 is available. It replaces preview build ", sut.StatusText, StringComparison.Ordinal);
        Assert.Equal("Roll back to 1.0.1", sut.InstallButtonText);
        Assert.True(sut.CanInstall);
        Assert.True(sut.HasReleaseLink);
    }

    /// <summary>Verifies that an update whose release has no verifiable installer offers only the release page.</summary>
    [Fact]
    public async Task CheckForUpdatesAsync_UpdateWithoutPackage_OffersOnlyReleasePage()
    {
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.UpdateAvailable("1.3.0", ReleaseUrl));
        var sut = BuildSut();

        await sut.CheckForUpdatesAsync();

        Assert.False(sut.CanInstall);
        Assert.False(sut.InstallUpdateCommand.CanExecute(null));
        Assert.True(sut.HasReleaseLink);
    }

    /// <summary>Verifies the happy path: download, verified, installer started, status says the app will restart.</summary>
    [Fact]
    public async Task InstallUpdateAsync_DownloadSucceeds_LaunchesInstaller()
    {
        var package = Package("1.3.0");
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.UpdateAvailable("1.3.0", ReleaseUrl, package));
        _updateInstallerMock.Setup(i => i.DownloadAsync(package, It.IsAny<IProgress<double>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateDownloadResult.Success(@"C:\Temp\DesktopOrganizer-Setup-1.3.0.exe"));
        _updateInstallerMock.Setup(i => i.LaunchInstaller(@"C:\Temp\DesktopOrganizer-Setup-1.3.0.exe")).Returns(true);
        var sut = BuildSut();
        await sut.CheckForUpdatesAsync();
        Assert.Equal("Install", sut.InstallButtonText);

        await sut.InstallUpdateAsync();

        _updateInstallerMock.Verify(i => i.LaunchInstaller(@"C:\Temp\DesktopOrganizer-Setup-1.3.0.exe"), Times.Once);
        Assert.Equal("Installing. DesktopOrganizer will close and start again.", sut.StatusText);
        Assert.False(sut.IsInstalling);
        Assert.False(sut.CanInstall);
    }

    /// <summary>Verifies that a failed verification never starts anything and explains why.</summary>
    [Fact]
    public async Task InstallUpdateAsync_VerificationFails_DoesNotLaunchAndShowsReason()
    {
        var package = Package("1.3.0");
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.UpdateAvailable("1.3.0", ReleaseUrl, package));
        _updateInstallerMock.Setup(i => i.DownloadAsync(package, It.IsAny<IProgress<double>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateDownloadResult.Failed(UpdateDownloadFailureKind.VerificationFailed));
        var sut = BuildSut();
        await sut.CheckForUpdatesAsync();

        await sut.InstallUpdateAsync();

        _updateInstallerMock.Verify(i => i.LaunchInstaller(It.IsAny<string>()), Times.Never);
        Assert.Equal("Couldn't install the update: the downloaded file failed the integrity check", sut.StatusText);
        Assert.True(sut.CanInstall);
    }

    /// <summary>Verifies that an installer that could not be started is reported, not silently ignored.</summary>
    [Fact]
    public async Task InstallUpdateAsync_LaunchFails_ShowsUnknownError()
    {
        var package = Package("1.3.0");
        _updateCheckServiceMock.Setup(s => s.CheckForUpdatesAsync(It.IsAny<UpdateChannel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateCheckResult.UpdateAvailable("1.3.0", ReleaseUrl, package));
        _updateInstallerMock.Setup(i => i.DownloadAsync(package, It.IsAny<IProgress<double>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UpdateDownloadResult.Success("setup.exe"));
        _updateInstallerMock.Setup(i => i.LaunchInstaller("setup.exe")).Returns(false);
        var sut = BuildSut();
        await sut.CheckForUpdatesAsync();

        await sut.InstallUpdateAsync();

        Assert.Equal("Couldn't install the update: unknown error", sut.StatusText);
    }

    /// <summary>Verifies that install is a no-op before any check offered something (the strict installer mock throws on any call).</summary>
    [Fact]
    public async Task InstallUpdateAsync_NothingOffered_DoesNothing()
    {
        var sut = BuildSut();

        await sut.InstallUpdateAsync();

        Assert.False(sut.IsInstalling);
        Assert.Equal(string.Empty, sut.StatusText);
    }

    private static UpdatePackage Package(string version) => new(
        version,
        $"DesktopOrganizer-Setup-{version}.exe",
        $"https://github.com/messire/desktop-organizer/releases/download/v{version}/DesktopOrganizer-Setup-{version}.exe",
        new string('a', 64),
        1024);

    private AboutViewModel BuildSut(bool isPackaged = false) =>
        new(
            _updateCheckServiceMock.Object,
            _updateInstallerMock.Object,
            _appSettings.Object,
            _linkLauncherMock.Object,
            TestLocalization.English,
            Mock.Of<IAppPackageContext>(c => c.IsPackaged == isPackaged));
}
