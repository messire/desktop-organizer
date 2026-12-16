using System.Windows.Media;
using System.Windows.Media.Animation;
using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>
/// The world map card, with a pulsing "you are here" dot at the approximate position of the WAN address (when the WAN
/// lookup is on and reported one). The map redraws only when the position, theme or DPI changes; the pulse is a
/// render-side animation at <see cref="PulseFrameRate"/> frames per second that runs only while the surface is
/// started (see <see cref="SetAnimating"/>).
/// </summary>
internal sealed class MapBlock(SystemMonitorSlot slot) : SystemMonitorBlock(slot)
{
    /// <summary>Frames per second of the pulse: smooth enough for a slow ring, far below the 60 Hz default.</summary>
    public const int PulseFrameRate = 12;

    private const double DotRadius = 3;
    private const double PulseMaxRadius = 13;
    private static readonly Duration PulseDuration = new(TimeSpan.FromSeconds(1.8));

    private bool _hasLocation;
    private GeoPoint _location;
    private bool _animating = true;
    private AnimationClock? _radiusClock;
    private AnimationClock? _opacityClock;

    /// <summary>Gets a value indicating whether the dot is drawn (a position is known).</summary>
    internal bool HasDot => _hasLocation;

    /// <summary>Gets the dot's centre in design units, or <see langword="null"/> when no position is known or the map asset is missing.</summary>
    internal Point? DotCenter { get; private set; }

    /// <summary>Maps a position to map units of <see cref="WorldMapGeometry"/> (equirectangular, 84°N to 58°S; outside latitudes clamp to the edge).</summary>
    /// <param name="location">The position.</param>
    /// <returns>The point in map units.</returns>
    public static Point Project(GeoPoint location)
    {
        var x = (Math.Clamp(location.Longitude, -180, 180) + 180) * 5;
        var y = (84 - Math.Clamp(location.Latitude, -58, 84)) * 5;
        return new Point(x, y);
    }

    /// <summary>Starts (resumes) or pauses the pulse; paused while the surface is stopped so no frame is rendered for it.</summary>
    /// <param name="animating">Whether the pulse should run.</param>
    public void SetAnimating(bool animating)
    {
        _animating = animating;
        foreach (var clock in new[] { _radiusClock, _opacityClock })
        {
            if (clock?.Controller is not { } controller)
            {
                continue;
            }

            if (animating)
            {
                controller.Resume();
            }
            else
            {
                controller.Pause();
            }
        }
    }

    /// <summary>Stops and drops the pulse clocks (the block is being replaced or has nothing to pulse).</summary>
    internal void StopPulse()
    {
        _radiusClock?.Controller?.Stop();
        _opacityClock?.Controller?.Stop();
        _radiusClock = null;
        _opacityClock = null;
    }

    /// <inheritdoc />
    protected override bool Observe(SystemMetricsSnapshot snapshot, DateTime now, bool snapshotChanged, SystemMonitorDrawContext context)
    {
        var has = snapshot.HasLocation;
        var location = has ? snapshot.Location : default;
        if (has == _hasLocation && location == _location)
        {
            return false;
        }

        _hasLocation = has;
        _location = location;
        return true;
    }

    /// <inheritdoc />
    protected override void Draw(DrawingContext dc, SystemMonitorDrawContext context)
    {
        DrawChrome(dc, context);
        DotCenter = null;
        var land = WorldMapGeometry.Land;
        if (land is null)
        {
            StopPulse();
            return;
        }

        var area = Slot.Content.Width > 0 && Slot.Content.Height > 0 ? Slot.Content : Slot.Bounds;
        var scale = Math.Min((area.Width - 16) / WorldMapGeometry.Width, (area.Height - 16) / WorldMapGeometry.Height);
        var x = area.X + ((area.Width - (WorldMapGeometry.Width * scale)) / 2);
        var y = area.Y + ((area.Height - (WorldMapGeometry.Height * scale)) / 2);

        // The outline is specified in map units so it keeps a hairline weight after scaling.
        var pen = new Pen(context.Palette.MapPen.Brush, 1.0 / scale) { LineJoin = PenLineJoin.Round };
        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x, y));
        dc.DrawGeometry(context.Palette.MapFill, pen, land);
        dc.Pop();

        if (!_hasLocation)
        {
            StopPulse();
            return;
        }

        var projected = Project(_location);
        var center = new Point(x + (projected.X * scale), y + (projected.Y * scale));
        DotCenter = center;
        EnsurePulse();
        var brush = context.Palette.Dot;
        dc.PushOpacity(0.7, _opacityClock);
        dc.DrawEllipse(brush, null, center, null, DotRadius, _radiusClock, DotRadius, _radiusClock);
        dc.Pop();
        dc.DrawEllipse(brush, null, center, DotRadius, DotRadius);
    }

    private void EnsurePulse()
    {
        if (_radiusClock is not null)
        {
            return;
        }

        var radius = new DoubleAnimation(DotRadius, PulseMaxRadius, PulseDuration) { RepeatBehavior = RepeatBehavior.Forever };
        var opacity = new DoubleAnimation(0.7, 0, PulseDuration) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(radius, PulseFrameRate);
        Timeline.SetDesiredFrameRate(opacity, PulseFrameRate);
        _radiusClock = radius.CreateClock();
        _opacityClock = opacity.CreateClock();
        SetAnimating(_animating);
    }
}

/// <summary>The LAN (and, when enabled, WAN) address lines.</summary>
internal sealed class IpBlock(SystemMonitorSlot slot, bool showWan) : SystemMonitorBlock(slot)
{
    private string? _lan;
    private string? _wan;

    /// <inheritdoc />
    protected override bool Observe(SystemMetricsSnapshot snapshot, DateTime now, bool snapshotChanged, SystemMonitorDrawContext context)
    {
        var lan = snapshot.HasLanIp ? snapshot.LanIp : context.Labels.NotAvailable;
        var wan = showWan ? (snapshot.HasWanIp ? snapshot.WanIp : context.Labels.NotAvailable) : null;
        var changed = !string.Equals(lan, _lan, StringComparison.Ordinal) || !string.Equals(wan, _wan, StringComparison.Ordinal);
        _lan = lan;
        _wan = wan;
        return changed;
    }

    /// <inheritdoc />
    protected override void Draw(DrawingContext dc, SystemMonitorDrawContext context)
    {
        DrawChrome(dc, context);
        var origin = Slot.TextOrigin;
        InfoLines.Draw(dc, context, origin, Slot.TextRight, context.Labels.Lan, _lan);
        if (_wan is not null)
        {
            InfoLines.Draw(dc, context, new Point(origin.X, origin.Y + SystemMonitorLayout.LineHeight), Slot.TextRight, context.Labels.Wan, _wan);
        }
    }
}

/// <summary>The ping round trip and the connection status derived from it.</summary>
internal sealed class PingBlock(SystemMonitorSlot slot) : SystemMonitorBlock(slot)
{
    private SystemMetricsPingStatus _kind;
    private bool _hasKind;
    private long _roundTripMs = -1;
    private SystemMonitorDrawContext? _formattedFor;
    private string _ping = string.Empty;
    private string _status = string.Empty;

    /// <inheritdoc />
    protected override bool Observe(SystemMetricsSnapshot snapshot, DateTime now, bool snapshotChanged, SystemMonitorDrawContext context)
    {
        // Compare the raw values first: the strings are formatted only when something actually changed.
        var hasKind = snapshot.HasPing;
        var kind = hasKind ? snapshot.PingStatus : default;
        var rtt = hasKind && kind == SystemMetricsPingStatus.Reply ? (long)snapshot.PingRoundTripMs : -1;
        if (hasKind == _hasKind && kind == _kind && rtt == _roundTripMs && ReferenceEquals(context, _formattedFor))
        {
            return false;
        }

        _formattedFor = context;
        _hasKind = hasKind;
        _kind = kind;
        _roundTripMs = rtt;
        var labels = context.Labels;
        if (hasKind && kind == SystemMetricsPingStatus.Reply)
        {
            _ping = snapshot.PingRoundTripMs.ToString(context.Culture) + labels.Milliseconds;
            _status = labels.Connected;
        }
        else if (hasKind && kind == SystemMetricsPingStatus.NoReply)
        {
            _ping = labels.NotAvailable;
            _status = labels.NoReply;
        }
        else
        {
            _ping = labels.NotAvailable;
            _status = labels.NotAvailable;
        }

        return true;
    }

    /// <inheritdoc />
    protected override void Draw(DrawingContext dc, SystemMonitorDrawContext context)
    {
        DrawChrome(dc, context);
        var origin = Slot.TextOrigin;
        InfoLines.Draw(dc, context, origin, Slot.TextRight, context.Labels.Ping, _ping);
        InfoLines.Draw(dc, context, new Point(origin.X, origin.Y + SystemMonitorLayout.LineHeight), Slot.TextRight, context.Labels.Status, _status);
    }
}

/// <summary>One "Label: value" line of the address and ping blocks.</summary>
internal static class InfoLines
{
    /// <summary>Draws the accent-colored label followed by the primary-colored value.</summary>
    /// <param name="dc">The drawing context.</param>
    /// <param name="context">Drawing resources.</param>
    /// <param name="origin">Top-left of the line.</param>
    /// <param name="right">Right edge the value may reach (the card's edge minus its padding).</param>
    /// <param name="label">The label (a colon is appended).</param>
    /// <param name="value">The value.</param>
    public static void Draw(DrawingContext dc, SystemMonitorDrawContext context, Point origin, double right, string label, string? value)
    {
        var labelText = context.Label(label + ":", 12, context.Palette.Accent);
        dc.DrawText(labelText, origin);
        dc.DrawText(context.Text(value ?? string.Empty, 12, context.Palette.Primary, maxWidth: right - origin.X - labelText.Width - 6), new Point(origin.X + labelText.Width + 6, origin.Y));
    }
}
