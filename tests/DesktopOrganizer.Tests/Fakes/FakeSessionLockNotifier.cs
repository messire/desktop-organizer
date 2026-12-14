using DesktopOrganizer.UI.Services;

namespace DesktopOrganizer.Tests.Fakes;

/// <summary>Hand-driven <see cref="ISessionLockNotifier"/>: the test raises lock / unlock itself.</summary>
internal sealed class FakeSessionLockNotifier : ISessionLockNotifier
{
    /// <inheritdoc />
    public event Action<bool>? LockChanged;

    /// <summary>Gets the number of attached handlers.</summary>
    public int SubscriberCount => LockChanged?.GetInvocationList().Length ?? 0;

    /// <summary>Raises <see cref="LockChanged"/>.</summary>
    /// <param name="locked"><see langword="true"/> for lock / disconnect, <see langword="false"/> for unlock.</param>
    public void Raise(bool locked) => LockChanged?.Invoke(locked);
}
