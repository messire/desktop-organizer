using System.ComponentModel;
using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.UI.Models;

/// <summary>
/// One entry in the About section's "Update channel" picker (ADR-052), consumed by
/// <c>AboutSection.xaml</c>'s <c>ComboBox</c> via <c>AboutViewModel.ChannelOptions</c>/
/// <c>SelectedChannelOption</c>. Same shape as <see cref="LanguageOption"/>: <see cref="Channel"/> never
/// changes, <see cref="DisplayName"/> is re-resolved on a hot language switch by <see cref="Refresh"/>.
/// </summary>
public sealed class UpdateChannelOption : INotifyPropertyChanged
{
    private string _displayName;

    /// <summary>
    /// Initializes a new instance of the <see cref="UpdateChannelOption"/> class, already resolved for
    /// <paramref name="localization"/>'s current culture.
    /// </summary>
    /// <param name="channel">The channel this option represents.</param>
    /// <param name="localization">Supplies the localized text; also consulted by <see cref="Refresh"/>.</param>
    public UpdateChannelOption(UpdateChannel channel, ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        Channel = channel;
        _displayName = Resolve(channel, localization);
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Gets the channel this option represents.</summary>
    public UpdateChannel Channel { get; }

    /// <summary>Gets the localized text shown in the picker for this option.</summary>
    public string DisplayName
    {
        get => _displayName;
        private set
        {
            if (_displayName == value) return;
            _displayName = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
        }
    }

    /// <summary>Re-resolves <see cref="DisplayName"/> for <paramref name="localization"/>'s current culture.</summary>
    /// <param name="localization">Supplies the localized text.</param>
    internal void Refresh(ILocalizationService localization) => DisplayName = Resolve(Channel, localization);

    private static string Resolve(UpdateChannel channel, ILocalizationService localization) =>
        localization.GetString(channel == UpdateChannel.Preview
            ? "Settings_About_Update_Channel_Preview"
            : "Settings_About_Update_Channel_Stable");
}
