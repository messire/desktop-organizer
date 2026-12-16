using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.Tests.Fakes;

/// <summary>Hand-driven <see cref="IDisplayPowerMonitor"/>: the test turns the display off and on itself.</summary>
internal sealed class FakeDisplayPowerMonitor : IDisplayPowerMonitor
{
    /// <inheritdoc />
    public event Action<bool>? DisplayOffChanged;

    /// <inheritdoc />
    public bool IsDisplayOff { get; private set; }

    /// <summary>Gets the number of attached handlers.</summary>
    public int SubscriberCount => DisplayOffChanged?.GetInvocationList().Length ?? 0;

    /// <summary>Sets the display state and raises <see cref="DisplayOffChanged"/>.</summary>
    /// <param name="off"><see langword="true"/> for display off.</param>
    public void Raise(bool off)
    {
        IsDisplayOff = off;
        DisplayOffChanged?.Invoke(off);
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
