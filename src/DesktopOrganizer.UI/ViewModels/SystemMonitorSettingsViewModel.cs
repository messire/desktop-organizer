using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.UI.Commands;
using DesktopOrganizer.UI.Localization;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Rendering.Monitor;
using DesktopOrganizer.UI.Services;
using DesktopOrganizer.UI.Theming;

namespace DesktopOrganizer.UI.ViewModels;

/// <summary>
/// Backs the "System monitor" settings section: add/remove the monitor of the active page and customize it (block
/// checkboxes, ping host, WAN-IP toggle, colors and card opacity). Every edit goes through <see cref="ISystemMonitorManager.Update"/>, which
/// persists it on the page and re-applies it to the live window.
/// </summary>
public sealed class SystemMonitorSettingsViewModel : INotifyPropertyChanged
{
    private const int MaxPingHostLength = 253;

    private readonly ISystemMonitorManager _manager;
    private readonly ILocalizationService _localization;
    private readonly IPageManager _pageManager;
    private readonly IConfirmationService _confirmation;
    private bool _syncing;
    private string _pingHost = SystemMonitorState.DefaultPingHost;
    private bool _wanIp;
    private bool _hasMonitor;
    private SystemMonitorAppearance _appearance = SystemMonitorAppearance.Theme;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMonitorSettingsViewModel"/> class.
    /// </summary>
    /// <param name="manager">The monitor manager.</param>
    /// <param name="localization">Resolves the block names.</param>
    /// <param name="pageManager">Names the active page in the section description.</param>
    /// <param name="confirmation">Asks before the monitor is removed.</param>
    /// <param name="colorPicker">Shows the "Custom…" color dialog of the color editor.</param>
    public SystemMonitorSettingsViewModel(
        ISystemMonitorManager manager,
        ILocalizationService localization,
        IPageManager pageManager,
        IConfirmationService confirmation,
        IColorPickerService colorPicker)
    {
        _manager = manager;
        _localization = localization;
        _pageManager = pageManager;
        _confirmation = confirmation;
        Blocks = [.. SystemMonitorBlockNames.All.Select(name => new SystemMonitorBlockOption(name, LabelOf(name), false, OnBlockToggled))];
        AddCommand = new RelayCommand(_manager.AddToCurrentPage, () => !_hasMonitor);
        RemoveCommand = new RelayCommand(RemoveWithConfirmation, () => _hasMonitor);
        Colors = new PanelColorEditorViewModel(
            colorPicker,
            () => _appearance.AccentColor ?? PanelColorPresets.Default.AccentHex,
            accent => UpdateAppearance(a => a with { AccentColor = accent }),
            () => _appearance.TextColor ?? PanelColorPresets.Default.DarkModeTextHex,
            text => UpdateAppearance(a => a with { TextColor = text }),
            (accent, text) => UpdateAppearance(a => a with { AccentColor = accent, TextColor = text }),
            () => UpdateAppearance(a => a with { AccentColor = null, TextColor = null, SurfaceOpacity = null, BackgroundColor = null, UploadColor = null, MapColor = null, DotColor = null, LoadLowColor = null, LoadMediumColor = null, LoadHighColor = null }),
            "Settings_SystemMonitor_ResetAppearance_Description");
        ExtraColors =
        [
            new SystemMonitorColorOption("Settings_SystemMonitor_Color_Background", () => _appearance.BackgroundColor, v => UpdateAppearance(a => a with { BackgroundColor = v }), colorPicker),
            new SystemMonitorColorOption("Settings_SystemMonitor_Color_Upload", () => _appearance.UploadColor, v => UpdateAppearance(a => a with { UploadColor = v }), colorPicker),
            new SystemMonitorColorOption("Settings_SystemMonitor_Color_Map", () => _appearance.MapColor, v => UpdateAppearance(a => a with { MapColor = v }), colorPicker),
            new SystemMonitorColorOption("Settings_SystemMonitor_Color_Dot", () => _appearance.DotColor, v => UpdateAppearance(a => a with { DotColor = v }), colorPicker),
            new SystemMonitorColorOption("Settings_SystemMonitor_Color_LoadLow", () => _appearance.LoadLowColor, v => UpdateAppearance(a => a with { LoadLowColor = v }), colorPicker),
            new SystemMonitorColorOption("Settings_SystemMonitor_Color_LoadMedium", () => _appearance.LoadMediumColor, v => UpdateAppearance(a => a with { LoadMediumColor = v }), colorPicker),
            new SystemMonitorColorOption("Settings_SystemMonitor_Color_LoadHigh", () => _appearance.LoadHighColor, v => UpdateAppearance(a => a with { LoadHighColor = v }), colorPicker),
        ];

        _manager.Changed += OnManagerChanged;
        _localization.CultureChanged += OnCultureChanged;
        SyncFromManager();
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Gets the monitor's other colors (background, upload graph, map, dot, load scale); empty ones follow the theme.</summary>
    public IReadOnlyList<SystemMonitorColorOption> ExtraColors { get; }

    /// <summary>Gets the color editor (accent and text color, shared with the panel settings).</summary>
    public PanelColorEditorViewModel Colors { get; }

    /// <summary>Gets or sets the card opacity (0.2–1); the theme default until changed.</summary>
    public double SurfaceOpacity
    {
        get => _appearance.EffectiveSurfaceOpacity();
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, SystemMonitorAppearance.MinSurfaceOpacity, 1) : SystemMonitorAppearance.DefaultSurfaceOpacity;
            if (Math.Abs(clamped - SurfaceOpacity) < 0.001)
            {
                return;
            }

            UpdateAppearance(a => a with { SurfaceOpacity = Math.Round(clamped, 2) });
        }
    }

    /// <summary>Gets a value indicating whether the WAN lookup has a block to show it in (the address line or the map dot).</summary>
    public bool IsWanUsable => IsIpEnabled || Blocks.Any(b => b.IsEnabled && b.Name == SystemMonitorBlockNames.Map);

    /// <summary>Gets the block checkboxes, in default order.</summary>
    public ObservableCollection<SystemMonitorBlockOption> Blocks { get; }

    /// <summary>Gets the command that adds a monitor to the active page.</summary>
    public RelayCommand AddCommand { get; }

    /// <summary>Gets the command that removes the active page's monitor.</summary>
    public RelayCommand RemoveCommand { get; }

    /// <summary>Gets a value indicating whether the active page has a monitor.</summary>
    public bool HasMonitor => _hasMonitor;

    /// <summary>Gets a value indicating whether the active page has no monitor.</summary>
    public bool HasNoMonitor => !_hasMonitor;

    /// <summary>Gets the section description with the name of the page the monitor settings apply to.</summary>
    public string OnPageDescription
        => _localization.GetString("Settings_SystemMonitor_OnPage_Description") + " "
            + _localization.Format("Settings_SystemMonitor_ActivePage_Format", ActivePageName());

    /// <summary>Gets a value indicating whether the ping block is shown, so its host field is relevant.</summary>
    public bool IsPingEnabled => Blocks.Any(b => b.IsEnabled && b.Name == SystemMonitorBlockNames.Ping);

    /// <summary>Gets a value indicating whether the address block is shown, so the WAN toggle is relevant.</summary>
    public bool IsIpEnabled => Blocks.Any(b => b.IsEnabled && b.Name == SystemMonitorBlockNames.Ip);

    /// <summary>
    /// Gets or sets the host the ping block targets. Blank restores the default; anything that is not a host name or an
    /// IPv4 address (a URL, a port, an IPv6 literal, …) is rejected and the previous value stays.
    /// </summary>
    public string PingHost
    {
        get => _pingHost;
        set
        {
            var host = NormalizePingHost(value);
            var changed = host is not null && host != _pingHost;
            if (changed)
            {
                _pingHost = host!;
            }

            // Always raised, even when nothing changed: the text box may show a rejected or normalized text that must snap back.
            Raise(nameof(PingHost));
            if (changed && !_syncing)
            {
                var applied = _pingHost;
                _manager.Update(state => state with { PingHost = applied });
            }
        }
    }

    /// <summary>Gets or sets a value indicating whether the WAN address is looked up (off by default).</summary>
    public bool WanIp
    {
        get => _wanIp;
        set
        {
            if (_wanIp == value)
            {
                return;
            }

            _wanIp = value;
            Raise(nameof(WanIp));
            if (!_syncing)
            {
                _manager.Update(state => state with { WanIp = value });
            }
        }
    }

    /// <summary>
    /// The block list after switching <paramref name="block"/> on or off: unknown names are kept where they are,
    /// a block switched on goes before the first listed block that follows it in the default order.
    /// </summary>
    /// <param name="current">The persisted list.</param>
    /// <param name="block">Canonical block name.</param>
    /// <param name="enabled">Whether the block should be shown.</param>
    /// <returns>The new persisted list.</returns>
    internal static IReadOnlyList<string> WithBlock(IReadOnlyList<string> current, string block, bool enabled)
    {
        var present = current.Any(b => string.Equals(b, block, StringComparison.OrdinalIgnoreCase));
        if (enabled && present)
        {
            return current;
        }

        var result = current.Where(b => !string.Equals(b, block, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!enabled)
        {
            return result;
        }

        var rank = RankOf(block);
        var insertAt = result.FindIndex(b => RankOf(b) > rank);
        result.Insert(insertAt < 0 ? result.Count : insertAt, block);
        return result;
    }

    /// <summary>
    /// Validates the ping host: blank gives the default, a DNS host name (letters, digits, hyphens, underscores, dots) or a
    /// dotted IPv4 address is kept (trimmed), anything else — URLs, ports, paths, IPv6, spaces — is rejected.
    /// </summary>
    /// <param name="value">The text the user typed.</param>
    /// <returns>The host to use, or <see langword="null"/> when the text is not acceptable.</returns>
    internal static string? NormalizePingHost(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return SystemMonitorState.DefaultPingHost;
        }

        if (trimmed.Length > MaxPingHostLength)
        {
            return null;
        }

        if (trimmed.All(c => char.IsAsciiDigit(c) || c == '.'))
        {
            // Looks numeric: it must be a real dotted-quad IPv4 address.
            return trimmed.Count(c => c == '.') == 3
                && IPAddress.TryParse(trimmed, out var address)
                && address.AddressFamily == AddressFamily.InterNetwork
                ? trimmed
                : null;
        }

        var labels = trimmed.Split('.');
        var valid = labels.All(label => label.Length is > 0 and <= 63
            && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_')
            && label[0] != '-' && label[^1] != '-');
        return valid ? trimmed : null;
    }

    private static int RankOf(string? name)
    {
        for (var i = 0; i < SystemMonitorBlockNames.All.Count; i++)
        {
            if (string.Equals(SystemMonitorBlockNames.All[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private string LabelOf(string block) => _localization.GetString(SystemMonitorBlockNames.LabelKey(block));

    private string ActivePageName()
    {
        var id = _pageManager.CurrentPage;
        return PageDisplayNames.Resolve(id, _pageManager.GetPageName(id), _localization.CurrentCulture);
    }

    private void RemoveWithConfirmation()
    {
        if (_confirmation.Confirm(
                _localization.GetString("SystemMonitor_Confirm_Remove_Message"),
                _localization.GetString("SystemMonitor_Confirm_Remove_Title"),
                MessageBoxImage.Warning))
        {
            _manager.RemoveFromCurrentPage();
        }
    }

    private void OnBlockToggled(SystemMonitorBlockOption option, bool enabled)
    {
        if (!_syncing && !enabled && Blocks.All(b => !b.IsEnabled))
        {
            // The last block cannot be switched off: undo (the checkbox is also disabled while it is the only one).
            option.SetEnabledSilently(true);
            return;
        }

        if (!_syncing)
        {
            _manager.Update(state => state with { Blocks = WithBlock(state.Blocks, option.Name, enabled) });
        }
    }

    private void OnManagerChanged(object? sender, EventArgs e) => SyncFromManager();

    private void OnCultureChanged(object? sender, CultureChangedEventArgs e)
    {
        Raise(nameof(OnPageDescription));
        foreach (var option in Blocks)
        {
            option.SetLabel(LabelOf(option.Name));
        }
    }

    private void SyncFromManager()
    {
        _syncing = true;
        try
        {
            var state = _manager.Current;
            var hadMonitor = _hasMonitor;
            _hasMonitor = state is not null;
            var enabled = state is null ? [] : SystemMonitorBlockNames.Normalize(state.Blocks);
            foreach (var option in Blocks)
            {
                option.SetEnabledSilently(enabled.Contains(option.Name));
            }

            _pingHost = state?.PingHost ?? SystemMonitorState.DefaultPingHost;
            _wanIp = state?.WanIp ?? false;
            _appearance = state?.Appearance ?? SystemMonitorAppearance.Theme;
            var onlyOne = Blocks.Count(b => b.IsEnabled) == 1;
            foreach (var option in Blocks)
            {
                option.SetCanToggle(!(onlyOne && option.IsEnabled));
            }

            Raise(nameof(PingHost));
            Raise(nameof(WanIp));
            Raise(nameof(IsPingEnabled));
            Raise(nameof(IsIpEnabled));
            Raise(nameof(IsWanUsable));
            Raise(nameof(SurfaceOpacity));
            Colors.Refresh();
            foreach (var option in ExtraColors)
            {
                option.Refresh();
            }

            Raise(nameof(OnPageDescription));
            if (hadMonitor != _hasMonitor)
            {
                Raise(nameof(HasMonitor));
                Raise(nameof(HasNoMonitor));
            }

            CommandManager.InvalidateRequerySuggested();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void UpdateAppearance(Func<SystemMonitorAppearance, SystemMonitorAppearance> change)
    {
        var next = change(_appearance);
        if (next == _appearance)
        {
            return;
        }

        _appearance = next;
        Raise(nameof(SurfaceOpacity));
        if (!_syncing && _hasMonitor)
        {
            _manager.Update(state => state with { Appearance = change(state.Appearance) });
        }
    }

    private void Raise(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
