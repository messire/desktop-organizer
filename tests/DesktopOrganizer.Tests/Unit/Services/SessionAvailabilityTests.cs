using DesktopOrganizer.UI.Services;
using Microsoft.Win32;

namespace DesktopOrganizer.Tests.Unit.Services;

/// <summary>
/// <see cref="SessionAvailability"/>: lock and disconnect are separate states, the session is unavailable while either
/// holds, and only a change of the combined value is reported.
/// </summary>
[Trait(UnitTests, "DesktopOrganizer.UI")]
public class SessionAvailabilityTests
{
    /// <summary>Lock then console reconnect (switch back to the console without unlocking) keeps the session unavailable.</summary>
    [Fact]
    public void ConsoleConnectAfterLock_DoesNotResume()
    {
        var sut = new SessionAvailability();

        Assert.True(sut.Apply(SessionSwitchReason.SessionLock));
        Assert.False(sut.Apply(SessionSwitchReason.ConsoleDisconnect));
        Assert.False(sut.Apply(SessionSwitchReason.ConsoleConnect));
        Assert.True(sut.IsUnavailable);

        Assert.True(sut.Apply(SessionSwitchReason.SessionUnlock));
        Assert.False(sut.IsUnavailable);
    }

    /// <summary>Unlock while still disconnected (unlocked over a remote session that then dropped) keeps it unavailable until reconnect.</summary>
    [Fact]
    public void UnlockWhileDisconnected_StaysUnavailableUntilReconnect()
    {
        var sut = new SessionAvailability();

        Assert.True(sut.Apply(SessionSwitchReason.RemoteDisconnect));
        Assert.False(sut.Apply(SessionSwitchReason.SessionLock));
        Assert.False(sut.Apply(SessionSwitchReason.SessionUnlock));
        Assert.True(sut.IsUnavailable);

        Assert.True(sut.Apply(SessionSwitchReason.RemoteConnect));
        Assert.False(sut.IsUnavailable);
    }

    /// <summary>Unrelated reasons and repeats report no change.</summary>
    [Fact]
    public void UnrelatedOrRepeatedReasons_ReportNoChange()
    {
        var sut = new SessionAvailability();

        Assert.False(sut.Apply(SessionSwitchReason.SessionLogon));
        Assert.False(sut.Apply(SessionSwitchReason.SessionUnlock));
        Assert.True(sut.Apply(SessionSwitchReason.SessionLock));
        Assert.False(sut.Apply(SessionSwitchReason.SessionLock));
    }
}
