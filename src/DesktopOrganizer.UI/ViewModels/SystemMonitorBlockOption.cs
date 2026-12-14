using System.ComponentModel;

namespace DesktopOrganizer.UI.ViewModels;

/// <summary>One block checkbox of the system monitor settings section.</summary>
public sealed class SystemMonitorBlockOption : INotifyPropertyChanged
{
    private readonly Action<SystemMonitorBlockOption, bool> _onToggled;
    private bool _isEnabled;
    private bool _canToggle = true;
    private string _label;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemMonitorBlockOption"/> class.
    /// </summary>
    /// <param name="name">Canonical block name.</param>
    /// <param name="label">Localized display name.</param>
    /// <param name="isEnabled">Whether the block is currently shown.</param>
    /// <param name="onToggled">Called with the new value when the user changes the checkbox.</param>
    internal SystemMonitorBlockOption(string name, string label, bool isEnabled, Action<SystemMonitorBlockOption, bool> onToggled)
    {
        Name = name;
        _label = label;
        _isEnabled = isEnabled;
        _onToggled = onToggled;
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Gets the canonical block name.</summary>
    public string Name { get; }

    /// <summary>Gets the localized display name.</summary>
    public string Label => _label;

    /// <summary>Gets or sets a value indicating whether the block is shown; setting it applies the change.</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value)
            {
                return;
            }

            _isEnabled = value;
            Raise(nameof(IsEnabled));
            _onToggled(this, value);
        }
    }

    /// <summary>Gets a value indicating whether the user may switch the block off (false for the only block left).</summary>
    public bool CanToggle => _canToggle;

    /// <summary>Replaces the label without applying anything (language switch).</summary>
    /// <param name="label">The new label.</param>
    internal void SetLabel(string label)
    {
        _label = label;
        Raise(nameof(Label));
    }

    /// <summary>Sets <see cref="CanToggle"/>.</summary>
    /// <param name="value">The new value.</param>
    internal void SetCanToggle(bool value)
    {
        if (_canToggle != value)
        {
            _canToggle = value;
            Raise(nameof(CanToggle));
        }
    }

    /// <summary>Sets <see cref="IsEnabled"/> without reporting it (state re-sync from the manager).</summary>
    /// <param name="value">The new value.</param>
    internal void SetEnabledSilently(bool value)
    {
        if (_isEnabled != value)
        {
            _isEnabled = value;
            Raise(nameof(IsEnabled));
        }
    }

    private void Raise(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
