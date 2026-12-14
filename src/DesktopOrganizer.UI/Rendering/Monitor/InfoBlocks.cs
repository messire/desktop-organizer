using System.Windows.Media;
using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>The world map card: drawn once (and again only after a theme or DPI change).</summary>
internal sealed class MapBlock(SystemMonitorSlot slot) : SystemMonitorBlock(slot)
{
    /// <inheritdoc />
    protected override bool Observe(SystemMetricsSnapshot snapshot, DateTime now, bool snapshotChanged, SystemMonitorDrawContext context) => false;

    /// <inheritdoc />
    protected override void Draw(DrawingContext dc, SystemMonitorDrawContext context)
    {
        DrawChrome(dc, context);
        var land = WorldMapGeometry.Land;
        if (land is null)
        {
            return;
        }

        var bounds = Slot.Bounds;
        var scale = Math.Min((bounds.Width - 16) / WorldMapGeometry.Width, (bounds.Height - 16) / WorldMapGeometry.Height);
        var x = bounds.X + ((bounds.Width - (WorldMapGeometry.Width * scale)) / 2);
        var y = bounds.Y + ((bounds.Height - (WorldMapGeometry.Height * scale)) / 2);

        // The outline is specified in map units so it keeps a hairline weight after scaling.
        var pen = new Pen(context.Palette.MapPen.Brush, 1.0 / scale) { LineJoin = PenLineJoin.Round };
        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x, y));
        dc.DrawGeometry(context.Palette.MapFill, pen, land);
        dc.Pop();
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
