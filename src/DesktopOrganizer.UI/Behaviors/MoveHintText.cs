using DesktopOrganizer.Services.Abstractions;

namespace DesktopOrganizer.UI.Behaviors;

/// <summary>
/// Builds the text of the one-time "the file was moved into the panel" hint (<see cref="HintPopupController.ShowMoveHint"/>)
/// as a pure function of the language and the folder the moved file lives in, so the wording is unit-testable
/// without a WPF popup.
/// </summary>
internal static class MoveHintText
{
    /// <summary>
    /// Composes the hint, naming <paramref name="folder"/> (where the file now lives).
    /// </summary>
    /// <param name="localization">Resolves the localized sentence for the current language.</param>
    /// <param name="folder">The managed panel-items folder (<c>AppStorageRoot.PanelItemsDirectory</c>).</param>
    /// <returns>The hint text.</returns>
    internal static string Compose(ILocalizationService localization, string folder)
    {
        ArgumentNullException.ThrowIfNull(localization);

        return localization.Format("Hint_Move_Message_Format", folder);
    }
}
