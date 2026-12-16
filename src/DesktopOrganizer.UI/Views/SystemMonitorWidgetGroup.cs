using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.UI.Interaction;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Rendering.Monitor;
using DesktopOrganizer.UI.Services;

namespace DesktopOrganizer.UI.Views;

/// <summary>
/// A page's system monitor as one <see cref="ISystemMonitorView"/>: one <see cref="SystemMonitorWindow"/> per widget
/// (<see cref="SystemMonitorLayout.BuildWidgets"/>), each moved and resized on its own like a panel (ADR-051 amendment
/// 2026-12-15). A widget with a stored geometry (<see cref="SystemMonitorState.Widgets"/>) goes there; one without sits
/// where it does in the strip at <see cref="SystemMonitorState.Geometry"/>, so the first start after the update looks
/// exactly like the strip did. Every window shares the page's one metrics lease, held by the manager.
/// </summary>
internal sealed class SystemMonitorWidgetGroup : ISystemMonitorView
{
    private readonly Func<SystemMonitorWindow> _windowFactory;
    private readonly IMonitorService _monitors;
    private readonly Action<IList<Rect>>? _collectPanels;
    private readonly Dictionary<string, SystemMonitorWindow> _windows = new(StringComparer.Ordinal);
    private bool _presented;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMonitorWidgetGroup"/> class.
    /// </summary>
    /// <param name="windowFactory">Creates a NEW monitor window per call.</param>
    /// <param name="monitors">Monitor topology, to place a widget that was never moved.</param>
    /// <param name="collectPanels">Fills a list with the visible panels' rectangles (desktop DIP); <see langword="null"/> means none.</param>
    public SystemMonitorWidgetGroup(Func<SystemMonitorWindow> windowFactory, IMonitorService monitors, Action<IList<Rect>>? collectPanels = null)
    {
        _windowFactory = windowFactory;
        _monitors = monitors;
        _collectPanels = collectPanels;
    }

    /// <inheritdoc />
    public event Action<string?, SystemMonitorGeometry>? GeometryChanged;

    /// <inheritdoc />
    public void Initialize(SystemMonitorState state) => Sync(state);

    /// <inheritdoc />
    public void UpdateConfiguration(SystemMonitorState state) => Sync(state);

    /// <inheritdoc />
    public void Present()
    {
        _presented = true;
        foreach (var window in _windows.Values)
        {
            window.Present();
        }
    }

    /// <inheritdoc />
    public void Suspend()
    {
        _presented = false;
        foreach (var window in _windows.Values)
        {
            window.Suspend();
        }
    }

    /// <inheritdoc />
    public bool ReassertAfterShellRestart()
    {
        // Every window is asked (each re-embeds itself); one dead window means the whole group is rebuilt.
        var alive = true;
        foreach (var window in _windows.Values)
        {
            alive &= window.ReassertAfterShellRestart();
        }

        return alive;
    }

    /// <inheritdoc />
    public void Close()
    {
        foreach (var window in _windows.Values)
        {
            window.CloseView();
        }

        _windows.Clear();
    }

    /// <summary>
    /// The geometry a widget starts with when none is stored: its rectangle in the strip, at the strip's placement and scale.
    /// </summary>
    /// <param name="state">The page's monitor state.</param>
    /// <param name="widget">The widget.</param>
    /// <param name="stripDesign">The design size of the whole strip.</param>
    /// <param name="monitors">Monitor topology.</param>
    /// <returns>The widget's geometry.</returns>
    internal static SystemMonitorGeometry DefaultGeometry(SystemMonitorState state, SystemMonitorWidgetPlan widget, Size stripDesign, IMonitorService monitors)
    {
        var strip = SystemMonitorPlacement.Resolve(state.Geometry, stripDesign, monitors);
        var scale = stripDesign.Height > 0 ? strip.Height / stripDesign.Height : 1;
        var rect = widget.StripRect;
        return state.Geometry with
        {
            X = (int)Math.Round(strip.X + (rect.X * scale)),
            Y = (int)Math.Round(strip.Y + (rect.Y * scale)),
            Width = (int)Math.Round(rect.Width * scale),
            Height = (int)Math.Round(rect.Height * scale),
            Extras = null,
        };
    }

    /// <summary>Fills <paramref name="buffer"/> with what <paramref name="moving"/> keeps its distance from: the panels and the other widgets' cards.</summary>
    /// <param name="moving">The widget being dragged.</param>
    /// <param name="buffer">The list to fill (cleared first).</param>
    internal void CollectObstacles(SystemMonitorWindow moving, List<Rect> buffer)
    {
        buffer.Clear();
        _collectPanels?.Invoke(buffer);
        foreach (var window in _windows.Values)
        {
            if (!ReferenceEquals(window, moving))
            {
                buffer.Add(window.CardBounds);
            }
        }
    }

    private void Sync(SystemMonitorState state)
    {
        var blocks = SystemMonitorBlockNames.Normalize(state.Blocks);
        var widgets = SystemMonitorLayout.BuildWidgets(blocks, state.WanIp);
        var stripDesign = SystemMonitorLayout.Build(blocks, state.WanIp).DesignSize;

        foreach (var key in _windows.Keys.Where(k => widgets.All(w => w.Key != k)).ToList())
        {
            _windows[key].CloseView();
            _windows.Remove(key);
        }

        foreach (var widget in widgets)
        {
            var geometry = state.Widgets.TryGetValue(widget.Key, out var stored)
                ? stored
                : DefaultGeometry(state, widget, stripDesign, _monitors);
            var projected = state with { Geometry = geometry };
            if (_windows.TryGetValue(widget.Key, out var window))
            {
                window.UpdateConfiguration(projected);
                continue;
            }

            window = _windowFactory();
            window.WidgetKey = widget.Key;
            window.CollectObstacles = CollectObstacles;
            var key = widget.Key;
            window.GeometryChanged += g => GeometryChanged?.Invoke(key, g);
            window.Initialize(projected);
            _windows[key] = window;
            if (_presented)
            {
                window.Present();
            }
        }
    }
}
