using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Services.Interfaces;

namespace DesktopOrganizer.Tests.Fakes;

/// <summary>
/// <see cref="IWanIpSource"/> driven by the test: it counts <see cref="Start"/>/<see cref="Stop"/> and "receives" an
/// address when the test calls <see cref="Raise"/>.
/// </summary>
internal sealed class FakeWanIpSource : IWanIpSource
{
    private int _starts;
    private int _stops;
    private Action? _onChanged;
    private string? _latest;

    /// <inheritdoc />
    public string? Latest => Volatile.Read(ref _latest);

    /// <inheritdoc />
    public GeoPoint? Location { get; private set; }

    /// <summary>Gets the number of <see cref="Start"/> calls.</summary>
    public int Starts => Volatile.Read(ref _starts);

    /// <summary>Gets the number of <see cref="Stop"/> calls.</summary>
    public int Stops => Volatile.Read(ref _stops);

    /// <summary>Gets a value indicating whether the lookup is currently started.</summary>
    public bool IsStarted => Volatile.Read(ref _onChanged) is not null;

    /// <inheritdoc />
    public void Start(Action onChanged)
    {
        Interlocked.Increment(ref _starts);
        Volatile.Write(ref _onChanged, onChanged);
    }

    /// <inheritdoc />
    public void Stop()
    {
        Interlocked.Increment(ref _stops);
        Volatile.Write(ref _onChanged, null);
        Volatile.Write(ref _latest, null);
        Location = null;
    }

    /// <summary>Sets <see cref="Latest"/> and notifies the service like the real provider does.</summary>
    /// <param name="address">The address text.</param>
    /// <param name="location">The position reported with it, if any.</param>
    public void Raise(string address, GeoPoint? location = null)
    {
        Location = location;
        Volatile.Write(ref _latest, address);
        Volatile.Read(ref _onChanged)?.Invoke();
    }

    /// <inheritdoc />
    public void Dispose() => Stop();
}
