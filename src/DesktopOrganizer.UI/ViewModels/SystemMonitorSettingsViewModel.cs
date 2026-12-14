using System.Collections.ObjectModel;
using System.ComponentModel;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.UI.Commands;
using DesktopOrganizer.UI.Models;
using DesktopOrganizer.UI.Rendering.Monitor;
using DesktopOrganizer.UI.Services;

namespace DesktopOrganizer.UI.ViewModels;

/// <summary>
/// Backs the "System monitor" settings section: add/remove the monitor of the active page and customize it (block
/// checkboxes, ping host, WAN-IP toggle). Every edit goes through <see cref="ISystemMonitorManager.Update"/>, which
/// persists it on the page and re-applies it to the live window.
/// </summary>
public sealed class SystemMonitorSettingsViewModel : INotifyPropertyChanged
{
    private const int MaxPingHostLength = 253;

    private readonly ISystemMonitorManager _manager;
    private readonly ILocalizationService _localization;
    private bool _syncing;
    private string _pingHost = SystemMonitorState.DefaultPingHost;
    private bool _wanIp;
    private bool _hasMonitor;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMonitorSettingsViewModel"/> class.
    /// </summary>
    /// <param name="manager">The monitor manager.</param>
    /// <param name="localization">Resolves the block names.</param>
    public SystemMonitorSettingsViewModel(ISystemMonitorManager manager, ILocalizationService localization)
    {
        _manager = manager;
        _localization = localization;
        Blocks = [.. SystemMonitorBlockNames.All.Select(name => new SystemMonitorBlockOption(name, LabelOf(name), false, OnBlockToggled))];
        AddCommand = new RelayCommand(_manager.AddToCurrentPage, () => !_hasMonitor);
        RemoveCommand = new RelayCommand(_manager.RemoveFromCurrentPage, () => _hasMonitor);

        _manager.Changed += OnManagerChanged;
        _localization.CultureChanged += OnCultureChanged;
        SyncFromManager();
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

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

    /// <summary>Gets or sets the host the ping block targets; blank restores the default.</summary>
    public string PingHost
    {
        get => _pingHost;
        set
        {
            var host = Normalize(value);
            if (host == _pingHost)
            {
                return;
            }

            _pingHost = host;
            Raise(nameof(PingHost));
            if (!_syncing)
            {
                _manager.Update(state => state with { PingHost = host });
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

    private static string Normalize(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return SystemMonitorState.DefaultPingHost;
        }

        // A host name or address has no spaces: keep the first token, bounded to the DNS name limit.
        var token = trimmed.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries)[0];
        return token.Length > MaxPingHostLength ? token[..MaxPingHostLength] : token;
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

    private void OnBlockToggled(SystemMonitorBlockOption option, bool enabled)
    {
        if (!_syncing)
        {
            _manager.Update(state => state with { Blocks = WithBlock(state.Blocks, option.Name, enabled) });
        }
    }

    private void OnManagerChanged(object? sender, EventArgs e) => SyncFromManager();

    private void OnCultureChanged(object? sender, CultureChangedEventArgs e)
    {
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
            Raise(nameof(PingHost));
            Raise(nameof(WanIp));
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

    private void Raise(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
