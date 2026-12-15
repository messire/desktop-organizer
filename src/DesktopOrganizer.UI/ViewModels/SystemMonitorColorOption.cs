using System.ComponentModel;
using System.Windows.Input;
using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.UI.Commands;
using DesktopOrganizer.UI.Converters;
using DesktopOrganizer.UI.Theming;

namespace DesktopOrganizer.UI.ViewModels;

/// <summary>
/// One optional color of the system monitor's palette (card background, upload graph, map, location dot, load scale):
/// a hex box, the "Custom…" dialog and a reset to the theme. An empty value means "follow the theme".
/// </summary>
public sealed class SystemMonitorColorOption : INotifyPropertyChanged
{
    private readonly Func<string?> _get;
    private readonly Action<string?> _set;
    private readonly IColorPickerService _colorPicker;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMonitorColorOption"/> class.
    /// </summary>
    /// <param name="labelKey">Localization key of the row label.</param>
    /// <param name="get">Reads the stored color (<see langword="null"/> = theme).</param>
    /// <param name="set">Writes the color (<see langword="null"/> = back to the theme).</param>
    /// <param name="colorPicker">The system color dialog.</param>
    internal SystemMonitorColorOption(string labelKey, Func<string?> get, Action<string?> set, IColorPickerService colorPicker)
    {
        LabelKey = labelKey;
        _get = get;
        _set = set;
        _colorPicker = colorPicker;
        PickCommand = new RelayCommand(Pick);
        ResetCommand = new RelayCommand(() => _set(null), () => _get() is not null);
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Gets the localization key of the row label.</summary>
    public string LabelKey { get; }

    /// <summary>Gets or sets the color as typed (<c>#RRGGBB</c>); empty follows the theme. An invalid entry is ignored.</summary>
    public string Hex
    {
        get => _get() ?? string.Empty;
        set
        {
            var trimmed = value?.Trim() ?? string.Empty;
            if (trimmed.Length == 0)
            {
                _set(null);
            }
            else if (HexBrushConverter.TryParseColor(trimmed, out _))
            {
                _set(trimmed.ToUpperInvariant());
            }

            Refresh();
        }
    }

    /// <summary>Gets a value indicating whether a color of its own is set (otherwise the theme's is used).</summary>
    public bool IsCustom => _get() is not null;

    /// <summary>Gets the command that opens the color dialog.</summary>
    public ICommand PickCommand { get; }

    /// <summary>Gets the command that returns this color to the theme.</summary>
    public ICommand ResetCommand { get; }

    /// <summary>Re-reads the value after the state changed elsewhere.</summary>
    public void Refresh()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Hex)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCustom)));
        CommandManager.InvalidateRequerySuggested();
    }

    private void Pick()
    {
        var picked = _colorPicker.PickColor(_get(), PanelColorPresets.CustomDialogSeed);
        if (picked is null || string.Equals(picked, _get(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _set(picked);
        Refresh();
    }
}
