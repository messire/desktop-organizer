namespace DesktopOrganizer.UI.Rendering.Monitor;

/// <summary>
/// Where one block draws, in design units (the surface scales the whole design uniformly to the window).
/// </summary>
/// <param name="Name">Canonical block name.</param>
/// <param name="Bounds">The block's card.</param>
/// <param name="DrawsChrome">Whether this block draws the card background (blocks sharing a card: only one does).</param>
/// <param name="TextOrigin">Top-left of the block's text lines (used by the address/ping blocks).</param>
/// <param name="TextRight">Right edge the block's text lines may reach (the card's right edge minus its padding).</param>
/// <param name="Content">The part of the card the block's graphic may use (the map: left of the address/ping column); empty means the whole card.</param>
/// <param name="RowStretch">How much taller than designed the card is; blocks with capped row heights spread their rows by it.</param>
internal sealed record SystemMonitorSlot(string Name, Rect Bounds, bool DrawsChrome, Point TextOrigin, double TextRight = 0, Rect Content = default, double RowStretch = 1);

/// <summary>One widget of the monitor (ADR-051 amendment 2026-12-15): a block, or the map/address/ping card, shown in its own window.</summary>
/// <param name="Key">The widget key, also its key in the persisted <c>systemMonitor.widgets</c> map (see <see cref="SystemMonitorLayout.WidgetKeyOf"/>).</param>
/// <param name="StripRect">Where the widget sits in the full strip, in strip design units (its default placement).</param>
/// <param name="Plan">The widget's own arrangement, its slots moved to its own origin.</param>
internal sealed record SystemMonitorWidgetPlan(string Key, Rect StripRect, SystemMonitorLayoutPlan Plan);

/// <summary>The computed arrangement of the enabled blocks.</summary>
/// <param name="Slots">One slot per enabled block, in drawing order.</param>
/// <param name="DesignSize">Size of the whole strip, in design units.</param>
internal sealed record SystemMonitorLayoutPlan(IReadOnlyList<SystemMonitorSlot> Slots, Size DesignSize);

/// <summary>
/// Arranges the monitor as a horizontal strip like the reference skin: clock and disks stacked left of the per-core
/// bars with the network graph under them (one cluster), then the three top lists, then the world map card with the
/// address and ping lines in a column to the right of the map (never over it). Blocks keep the persisted order; a cluster sits where its first member is, the
/// map/address/ping group where its first member is.
/// </summary>
internal static class SystemMonitorLayout
{
    /// <summary>Height of the whole strip.</summary>
    public const double DesignHeight = 300;

    /// <summary>Height of one text line of the address/ping blocks.</summary>
    public const double LineHeight = 20;

    /// <summary>The widget key of the map, address and ping card (the three share one card).</summary>
    public const string InfoWidget = "info";

    /// <summary>The empty margin around a widget's card in its own window, in design units (half the gap between cards).</summary>
    public const double WidgetMargin = Gap / 2;

    private const double Pad = 8;
    private const double Gap = 8;
    private const double LeftColumnWidth = 262;
    private const double CoresWidth = 210;
    private const double NetOnlyWidth = 340;
    private const double ListWidth = 164;
    private const double MapCardWidth = 440;
    private const double MapAreaWidth = 400;
    private const double TextCardWidth = 210;
    private const double ClockHeight = 84;
    private const double TopRowHeight = 160;
    private const double TextPad = 12;
    private const double MapTextWidth = 215;

    /// <summary>The widget a block belongs to: the map, address and ping blocks share <see cref="InfoWidget"/>, every other block is its own.</summary>
    /// <param name="block">Canonical block name.</param>
    /// <returns>The widget key.</returns>
    public static string WidgetKeyOf(string block)
        => block is SystemMonitorBlockNames.Map or SystemMonitorBlockNames.Ip or SystemMonitorBlockNames.Ping ? InfoWidget : block;

    /// <summary>
    /// Splits the strip into widgets: each one keeps the size it has in the strip (so the default arrangement looks exactly
    /// like the strip) plus a <see cref="WidgetMargin"/> margin (half the gap, so neighbours touch), with its slots moved to its own origin.
    /// </summary>
    /// <param name="blocks">Canonical, de-duplicated block names in display order.</param>
    /// <param name="showWanIp">Whether the address block shows a WAN line.</param>
    /// <returns>The widgets, in strip order.</returns>
    public static IReadOnlyList<SystemMonitorWidgetPlan> BuildWidgets(IReadOnlyList<string> blocks, bool showWanIp)
    {
        var strip = Build(blocks, showWanIp);
        var result = new List<SystemMonitorWidgetPlan>();
        foreach (var group in strip.Slots.GroupBy(s => WidgetKeyOf(s.Name)))
        {
            var bounds = Rect.Empty;
            foreach (var slot in group)
            {
                bounds.Union(slot.Bounds);
            }

            var rect = new Rect(bounds.X - WidgetMargin, bounds.Y - WidgetMargin, bounds.Width + (2 * WidgetMargin), bounds.Height + (2 * WidgetMargin));
            var dx = -rect.X;
            var dy = -rect.Y;
            var slots = group.Select(s => s with
            {
                Bounds = Offset(s.Bounds, dx, dy),
                TextOrigin = s.TextOrigin == default ? default : new Point(s.TextOrigin.X + dx, s.TextOrigin.Y + dy),
                TextRight = s.TextRight == 0 ? 0 : s.TextRight + dx,
                Content = s.Content == default ? default : Offset(s.Content, dx, dy),
            }).ToList();
            result.Add(new SystemMonitorWidgetPlan(group.Key, rect, new SystemMonitorLayoutPlan(slots, rect.Size)));
        }

        return result;
    }

    /// <summary>
    /// Fits a widget's arrangement to a window with other proportions: the design grows by <paramref name="extra"/>, the cards
    /// with it, text keeps its size. The address/ping column stays at the right of the map, the map gets the added room.
    /// </summary>
    /// <param name="plan">A widget's own arrangement (see <see cref="BuildWidgets"/>).</param>
    /// <param name="extra">The added design units per axis.</param>
    /// <returns>The stretched arrangement.</returns>
    public static SystemMonitorLayoutPlan Stretch(SystemMonitorLayoutPlan plan, Size extra)
    {
        var textShift = plan.Slots.Any(s => s.Name == SystemMonitorBlockNames.Map) ? extra.Width : 0;
        var slots = plan.Slots.Select(s => s with
        {
            Bounds = Grow(s.Bounds, extra),
            TextOrigin = new Point(s.TextOrigin.X + textShift, s.TextOrigin.Y),
            TextRight = s.TextRight + extra.Width,
            Content = s.Content == default ? default : Grow(s.Content, extra),
            RowStretch = s.Bounds.Height > 0 ? (s.Bounds.Height + extra.Height) / s.Bounds.Height : 1,
        }).ToList();
        return new SystemMonitorLayoutPlan(slots, new Size(plan.DesignSize.Width + extra.Width, plan.DesignSize.Height + extra.Height));
    }

    /// <summary>Builds the arrangement for the enabled blocks.</summary>
    /// <param name="blocks">Canonical, de-duplicated block names in display order (see <see cref="SystemMonitorBlockNames.Normalize"/>).</param>
    /// <param name="showWanIp">Whether the address block shows a WAN line.</param>
    /// <returns>The plan; empty slots (and a minimal size) when no block is enabled.</returns>
    public static SystemMonitorLayoutPlan Build(IReadOnlyList<string> blocks, bool showWanIp)
    {
        var slots = new List<SystemMonitorSlot>();
        var innerHeight = DesignHeight - (2 * Pad);
        var x = Pad;
        var clusterDone = false;
        var infoDone = false;

        foreach (var name in blocks)
        {
            switch (name)
            {
                case SystemMonitorBlockNames.Clock or SystemMonitorBlockNames.Disks or SystemMonitorBlockNames.Cpu or SystemMonitorBlockNames.Net when !clusterDone:
                    clusterDone = true;
                    x += AddCluster(slots, blocks, x, innerHeight) + Gap;
                    break;
                case SystemMonitorBlockNames.TopCpu or SystemMonitorBlockNames.TopGpu or SystemMonitorBlockNames.TopRam:
                    slots.Add(new SystemMonitorSlot(name, new Rect(x, Pad, ListWidth, innerHeight), true, default));
                    x += ListWidth + Gap;
                    break;
                case SystemMonitorBlockNames.Map or SystemMonitorBlockNames.Ip or SystemMonitorBlockNames.Ping when !infoDone:
                    infoDone = true;
                    x += AddInfoGroup(slots, blocks, x, innerHeight, showWanIp) + Gap;
                    break;
                default:
                    break;
            }
        }

        var width = slots.Count == 0 ? 2 * Pad : x - Gap + Pad;
        return new SystemMonitorLayoutPlan(slots, new Size(width, DesignHeight));
    }

    private static Rect Offset(Rect rect, double dx, double dy) => new(rect.X + dx, rect.Y + dy, rect.Width, rect.Height);

    private static Rect Grow(Rect rect, Size extra) => new(rect.X, rect.Y, rect.Width + extra.Width, rect.Height + extra.Height);

    private static double AddCluster(List<SystemMonitorSlot> slots, IReadOnlyList<string> blocks, double x, double innerHeight)
    {
        var hasClock = blocks.Contains(SystemMonitorBlockNames.Clock);
        var hasDisks = blocks.Contains(SystemMonitorBlockNames.Disks);
        var hasCpu = blocks.Contains(SystemMonitorBlockNames.Cpu);
        var hasNet = blocks.Contains(SystemMonitorBlockNames.Net);
        var hasLeft = hasClock || hasDisks;

        var topHeight = hasNet && (hasLeft || hasCpu) ? TopRowHeight : innerHeight;
        var width = (hasLeft ? LeftColumnWidth : 0) + (hasLeft && hasCpu ? Gap : 0) + (hasCpu ? CoresWidth : 0);
        if (width == 0)
        {
            width = NetOnlyWidth;
        }

        // Left column: clock above disks.
        if (hasClock)
        {
            var height = hasDisks ? ClockHeight : topHeight;
            slots.Add(new SystemMonitorSlot(SystemMonitorBlockNames.Clock, new Rect(x, Pad, LeftColumnWidth, height), true, default));
        }

        if (hasDisks)
        {
            var top = Pad + (hasClock ? ClockHeight + Gap : 0);
            var height = Pad + topHeight - top;
            slots.Add(new SystemMonitorSlot(SystemMonitorBlockNames.Disks, new Rect(x, top, LeftColumnWidth, height), true, default));
        }

        if (hasCpu)
        {
            var cpuX = x + (hasLeft ? LeftColumnWidth + Gap : 0);
            slots.Add(new SystemMonitorSlot(SystemMonitorBlockNames.Cpu, new Rect(cpuX, Pad, CoresWidth, topHeight), true, default));
        }

        if (hasNet)
        {
            var top = hasLeft || hasCpu ? Pad + TopRowHeight + Gap : Pad;
            slots.Add(new SystemMonitorSlot(SystemMonitorBlockNames.Net, new Rect(x, top, width, Pad + innerHeight - top), true, default));
        }

        return width;
    }

    private static double AddInfoGroup(List<SystemMonitorSlot> slots, IReadOnlyList<string> blocks, double x, double innerHeight, bool showWanIp)
    {
        var hasMap = blocks.Contains(SystemMonitorBlockNames.Map);
        var hasIp = blocks.Contains(SystemMonitorBlockNames.Ip);
        var hasPing = blocks.Contains(SystemMonitorBlockNames.Ping);

        var ipLines = hasIp ? (showWanIp ? 2 : 1) : 0;
        var pingLines = hasPing ? 2 : 0;
        var hasText = hasIp || hasPing;
        var width = hasMap ? (hasText ? MapAreaWidth + MapTextWidth : MapCardWidth) : TextCardWidth;
        var height = hasMap ? innerHeight : (2 * TextPad) + ((ipLines + pingLines) * LineHeight);
        var card = new Rect(x, Pad, width, height);
        var textX = hasMap ? card.Right - MapTextWidth : card.Left + TextPad;
        var textY = card.Top + TextPad;
        var textRight = card.Right - TextPad;

        if (hasMap)
        {
            var mapArea = hasText ? new Rect(card.Left, card.Top, MapAreaWidth, card.Height) : card;
            slots.Add(new SystemMonitorSlot(SystemMonitorBlockNames.Map, card, true, default, 0, mapArea));
        }

        if (hasIp)
        {
            slots.Add(new SystemMonitorSlot(SystemMonitorBlockNames.Ip, card, !hasMap, new Point(textX, textY), textRight));
        }

        if (hasPing)
        {
            slots.Add(new SystemMonitorSlot(
                SystemMonitorBlockNames.Ping, card, !hasMap && !hasIp, new Point(textX, textY + (ipLines * LineHeight)), textRight));
        }

        return width;
    }
}
