using System.IO;

namespace DesktopOrganizer.Services.Storage;

/// <summary>
/// Single source of truth for the per-user app-data root every persistent surface lives under:
/// the versioned JSON state store (<c>State\</c>, ADR-024), moved-in panel items
/// (<c>PanelItems\</c>, ADR-009/012), the diagnostics log (<c>Logs\</c>, ADR-027) and the
/// process-lifetime storage lock (<c>.storage-lock</c>, ADR-024 D-8).
/// </summary>
/// <remarks>
/// <para>
/// <b>Debug and Release builds use different roots</b> (ADR-024 amendment 2026-09-25). A Debug
/// build is by definition a developer run from the IDE; a Release build is what the installer ships
/// as the user's working application. Before this split both wrote to the same
/// <c>%LOCALAPPDATA%\DesktopOrganizer</c>, so every experimental panel, page and layout created
/// while developing showed up in the installed application (and vice versa), and a development run
/// could rotate away the working <c>.bak</c>. Deciding by build configuration rather than by a
/// runtime flag keeps the working application's storage unreachable from a developer build without
/// any flag to remember or forget.
/// </para>
/// <para>
/// The single-instance guard (ADR-023) is deliberately <em>not</em> split by root: it stays one
/// instance per user regardless of build configuration, so a developer build never runs alongside
/// the installed application and both never race for the desktop.
/// </para>
/// </remarks>
public static class AppStorageRoot
{
    /// <summary>
    /// Folder name a Release build — i.e. the installed, working application — stores everything in
    /// (under <c>%LOCALAPPDATA%</c>). The installer's <c>[UninstallDelete]</c> section does
    /// <b>not</b> touch this folder — it only ever removes <c>{app}</c> (the program files) — so
    /// <c>State\</c>/<c>Logs\</c> here are always left in place across an uninstall, and
    /// <c>PanelItems\</c> is instead emptied out beforehand by the <c>--restore-panel-items</c>
    /// command-line switch (see <c>PanelItemsUninstallRestorer</c>, wired into <c>[UninstallRun]</c>)
    /// rather than deleted wholesale, since files under it were moved there, not copied. See the
    /// README's own "Uninstall" section.
    /// </summary>
    public const string ReleaseFolderName = "DesktopOrganizer";

    /// <summary>
    /// Folder name a Debug build — a developer run — stores everything in (same parent as
    /// <see cref="ReleaseFolderName"/>). Isolated from <see cref="ReleaseFolderName"/> so development
    /// never touches the working application's data.
    /// </summary>
    public const string DebugFolderName = "DesktopOrganizer.Dev";

#if DEBUG
    /// <summary>Folder name in effect for this build (Debug ⇒ <see cref="DebugFolderName"/>).</summary>
    public const string FolderName = DebugFolderName;

    /// <summary>Whether this is a Debug build (selects the <c>.Dev</c> root).</summary>
    internal const bool IsDebugBuild = true;
#else
    /// <summary>Folder name in effect for this build (Release ⇒ <see cref="ReleaseFolderName"/>).</summary>
    public const string FolderName = ReleaseFolderName;

    /// <summary>Whether this is a Debug build (selects the <c>.Dev</c> root).</summary>
    internal const bool IsDebugBuild = false;
#endif

    /// <summary>Name of the managed moved-in files folder directly under the root.</summary>
    private const string PanelItemsFolderName = "PanelItems";

    /// <summary>Name of the diagnostics log folder directly under the root.</summary>
    private const string LogsFolderName = "Logs";

    private static readonly Lazy<string> DefaultRoot = new(
        () => Resolve(IsDebugBuild, Environment.GetFolderPath),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Gets the absolute storage root for this process, resolved once:
    /// <c>%LOCALAPPDATA%\</c><see cref="FolderName"/>. Tests never use this — every store has an internal
    /// root-override constructor pointing at a disposable temp folder.
    /// </summary>
    public static string Default => DefaultRoot.Value;

    /// <summary>Gets the folder moved-in panel items live in: <c>PanelItems</c> directly under <see cref="Default"/>.</summary>
    public static string PanelItemsDirectory => Path.Combine(Default, PanelItemsFolderName);

    /// <summary>Gets the diagnostics log folder: <c>Logs</c> directly under <see cref="Default"/>.</summary>
    public static string LogsDirectory => Path.Combine(Default, LogsFolderName);

    /// <summary>
    /// Pure root resolution: the folder-name table (build configuration) under <c>%LOCALAPPDATA%</c>.
    /// </summary>
    /// <param name="isDebug">Whether this is a Debug build (<c>.Dev</c> folder name).</param>
    /// <param name="getFolder">Special-folder lookup (<see cref="Environment.GetFolderPath(Environment.SpecialFolder)"/> in production).</param>
    /// <returns>The absolute storage root.</returns>
    internal static string Resolve(bool isDebug, Func<Environment.SpecialFolder, string> getFolder)
    {
        ArgumentNullException.ThrowIfNull(getFolder);

        var folderName = isDebug ? DebugFolderName : ReleaseFolderName;
        return Path.Combine(getFolder(Environment.SpecialFolder.LocalApplicationData), folderName);
    }
}
