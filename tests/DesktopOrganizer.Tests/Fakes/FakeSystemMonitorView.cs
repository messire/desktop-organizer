using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Services;

namespace DesktopOrganizer.Tests.Fakes;

/// <summary>A recording <see cref="ISystemMonitorView"/> standing in for the WPF window.</summary>
internal sealed class FakeSystemMonitorView : ISystemMonitorView
{
    /// <inheritdoc />
    public event Action<string?, SystemMonitorGeometry>? GeometryChanged;

    /// <summary>Gets a value indicating whether the window is currently shown.</summary>
    public bool IsShown { get; private set; }

    /// <summary>Gets a value indicating whether <see cref="Close"/> was called.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>Gets how many times <see cref="Present"/> was called.</summary>
    public int PresentCount { get; private set; }

    /// <summary>Gets how many times <see cref="Suspend"/> was called.</summary>
    public int SuspendCount { get; private set; }

    /// <summary>Gets how many times <see cref="Initialize"/> was called.</summary>
    public int InitializeCount { get; private set; }

    /// <summary>Gets the state of the last <see cref="UpdateConfiguration"/> call.</summary>
    public SystemMonitorState? LastConfiguration { get; private set; }

    /// <summary>Gets or sets what <see cref="ReassertAfterShellRestart"/> reports (false = the window died).</summary>
    public bool Survives { get; set; } = true;

    /// <inheritdoc />
    public void Initialize(SystemMonitorState state) => InitializeCount++;

    /// <inheritdoc />
    public void UpdateConfiguration(SystemMonitorState state) => LastConfiguration = state;

    /// <inheritdoc />
    public void Present()
    {
        PresentCount++;
        IsShown = true;
    }

    /// <inheritdoc />
    public void Suspend()
    {
        SuspendCount++;
        IsShown = false;
    }

    /// <inheritdoc />
    public bool ReassertAfterShellRestart() => Survives;

    /// <inheritdoc />
    public void Close()
    {
        IsClosed = true;
        IsShown = false;
    }

    /// <summary>Simulates the user finishing a move/resize gesture.</summary>
    /// <param name="geometry">The new geometry.</param>
    /// <param name="widget">The widget moved, or <see langword="null"/> for the whole strip.</param>
    public void RaiseGeometryChanged(SystemMonitorGeometry geometry, string? widget = null) => GeometryChanged?.Invoke(widget, geometry);
}
