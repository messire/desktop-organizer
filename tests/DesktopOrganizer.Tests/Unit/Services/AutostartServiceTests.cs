using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.UI.Services;
using Microsoft.Win32;
using Moq;

namespace DesktopOrganizer.Tests.Unit.Services;

/// <summary>
/// <see cref="AutostartService"/> contract: the HKCU <c>Run</c> value is the source of truth, including the Task Manager flag under <c>StartupApproved\Run</c> (1.0.1: a Run value Windows
/// disabled there counts as off, enabling clears the flag) and the Debug build's session-only mode (1.0.1: a
/// developer build never registers <c>bin\Debug</c> for autostart). Registry assertions use disposable, per-test
/// HKCU sub-keys (<c>Software\DesktopOrganizer.Tests\&lt;GUID&gt;\...</c>, via the internal constructor), never
/// the real keys: a test process killed mid-run must not leave an autostart entry behind.
/// </summary>
[Trait(UnitTests, "DesktopOrganizer.UI")]
public sealed class AutostartServiceTests : IDisposable
{
    private static readonly byte[] StartupApprovedDisabled = [0x03, 0, 0, 0, 0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x70, 0x01];
    private static readonly byte[] StartupApprovedEnabledLegacy = [0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    private readonly Mock<IAppLog> _log = new();
    private readonly string _valueName = AutostartService.InstallerValueName;
    private readonly string _rootKeyPath = @"Software\DesktopOrganizer.Tests\" + Guid.NewGuid().ToString("N");
    private readonly string _runKeyPath;
    private readonly string _approvedKeyPath;

    /// <summary>Initializes a new instance of the <see cref="AutostartServiceTests"/> class.</summary>
    public AutostartServiceTests()
    {
        _runKeyPath = _rootKeyPath + @"\Run";
        _approvedKeyPath = _rootKeyPath + @"\StartupApproved";
    }

    /// <summary>Removes the disposable sub-key tree, whatever a failed test left behind.</summary>
    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_rootKeyPath, throwOnMissingSubKey: false);
    }

    /// <summary>Verifies that the Run value is the source of truth.</summary>
    [Fact]
    public void IsEnabled_RoundTripsThroughTheRunValue()
    {
        var sut = Build();
        Assert.False(sut.IsEnabled);

        sut.IsEnabled = true;
        Assert.True(sut.IsEnabled);
        Assert.NotNull(ReadRunValue());

        sut.IsEnabled = false;
        Assert.False(sut.IsEnabled);
        Assert.Null(ReadRunValue());
    }

    /// <summary>
    /// Verifies that a Run value Windows has switched off in Task Manager (<c>StartupApproved</c> first byte with
    /// bit 0 set) reads as disabled: Windows will not launch it, so the toggle must not claim it is on.
    /// </summary>
    [Fact]
    public void IsEnabled_RunValuePresentButDisabledByStartupApproved_IsFalse()
    {
        WriteRunValue("\"C:\\does\\not\\exist.exe\"");
        WriteApprovedValue(StartupApprovedDisabled);
        var sut = Build();

        Assert.False(sut.IsEnabled);
    }

    /// <summary>Verifies that an enabled <c>StartupApproved</c> entry (<c>02</c> or the older <c>06</c>) does not hide a present Run value.</summary>
    /// <param name="firstByte">First byte of the <c>StartupApproved</c> data.</param>
    [Theory]
    [InlineData(0x02)]
    [InlineData(0x06)]
    public void IsEnabled_RunValuePresentAndStartupApprovedEnabled_IsTrue(byte firstByte)
    {
        WriteRunValue("\"C:\\does\\not\\exist.exe\"");
        var data = (byte[])StartupApprovedEnabledLegacy.Clone();
        data[0] = firstByte;
        WriteApprovedValue(data);
        var sut = Build();

        Assert.True(sut.IsEnabled);
    }

    /// <summary>
    /// Verifies that enabling from the app after the user disabled the entry in Task Manager rewrites the
    /// <c>StartupApproved</c> flag to "enabled" (the exact 12 bytes Windows writes), so the new Run value is actually
    /// launched - the 1.0.1 "toggle does nothing" symptom.
    /// </summary>
    [Fact]
    public void IsEnabled_SetTrue_WhenDisabledByStartupApproved_ReenablesTheFlag()
    {
        WriteRunValue("\"C:\\old\\path.exe\"");
        WriteApprovedValue(StartupApprovedDisabled);
        var sut = Build();

        sut.IsEnabled = true;

        Assert.True(sut.IsEnabled);
        Assert.Equal(new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, ReadApprovedValue());
        Assert.Equal($"\"{Environment.ProcessPath}\"", ReadRunValue());
    }

    /// <summary>Verifies that enabling with no <c>StartupApproved</c> entry creates none: absence already means enabled.</summary>
    [Fact]
    public void IsEnabled_SetTrue_WithoutStartupApprovedEntry_CreatesNone()
    {
        var sut = Build();

        sut.IsEnabled = true;

        Assert.True(sut.IsEnabled);
        Assert.Null(ReadApprovedValue());
    }

    /// <summary>Verifies that disabling removes the <c>StartupApproved</c> entry together with the Run value.</summary>
    [Fact]
    public void IsEnabled_SetFalse_RemovesStartupApprovedEntryToo()
    {
        WriteRunValue("\"C:\\does\\not\\exist.exe\"");
        WriteApprovedValue(StartupApprovedDisabled);
        var sut = Build();

        sut.IsEnabled = false;

        Assert.Null(ReadRunValue());
        Assert.Null(ReadApprovedValue());
    }

    /// <summary>
    /// Verifies the Debug build's mode (<see cref="AutostartService.PersistsToRegistry"/> false): the toggle
    /// round-trips in memory only and the registry is neither read nor written.
    /// </summary>
    [Fact]
    public void IsEnabled_SessionOnly_RoundTripsInMemoryAndNeverTouchesRegistry()
    {
        WriteRunValue("\"C:\\does\\not\\exist.exe\"");
        var sut = Build(persistsToRegistry: false);
        Assert.False(sut.IsEnabled);

        sut.IsEnabled = true;
        Assert.True(sut.IsEnabled);

        sut.IsEnabled = false;
        Assert.False(sut.IsEnabled);
        Assert.NotNull(ReadRunValue());
    }

    private AutostartService Build(bool persistsToRegistry = true) =>
        new(_log.Object, persistsToRegistry, _valueName, _runKeyPath, _approvedKeyPath);

    private void WriteRunValue(string data)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_runKeyPath);
        key.SetValue(_valueName, data);
    }

    private object? ReadRunValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath);
        return key?.GetValue(_valueName);
    }

    private void WriteApprovedValue(byte[] data)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_approvedKeyPath);
        key.SetValue(_valueName, data, RegistryValueKind.Binary);
    }

    private byte[]? ReadApprovedValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_approvedKeyPath);
        return key?.GetValue(_valueName) as byte[];
    }
}
