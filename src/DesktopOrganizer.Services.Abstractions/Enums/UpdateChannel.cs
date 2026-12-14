namespace DesktopOrganizer.Services.Abstractions;

/// <summary>
/// Which GitHub Releases the update check considers (ADR-052): only regular releases, or regular
/// releases plus pre-releases. Persisted in <c>user.config</c> as the member NAME (never the numeric
/// value), parsed back with <see cref="UpdateChannelParser.ParseOrStable"/>.
/// </summary>
/// <remarks>
/// <c>default(UpdateChannel)</c> is <see cref="Stable"/>, the product default.
/// </remarks>
public enum UpdateChannel
{
    /// <summary>Only regular (non-pre-release) GitHub Releases. The default.</summary>
    Stable,

    /// <summary>Regular releases and pre-releases (<c>vX.Y.Z-preview.N</c> tags); the newest of either wins.</summary>
    Preview,
}

/// <summary>
/// Tolerant conversion between <see cref="UpdateChannel"/> and its persisted <c>user.config</c> string.
/// </summary>
public static class UpdateChannelParser
{
    /// <summary>
    /// Parses a persisted channel name. Never throws: an empty, unknown or numeric value (for example one
    /// written by a future build with a third channel) falls back to <see cref="UpdateChannel.Stable"/>.
    /// </summary>
    /// <param name="value">The persisted value, e.g. <c>"Preview"</c>.</param>
    /// <returns>The channel; <see cref="UpdateChannel.Stable"/> for anything unrecognized.</returns>
    public static UpdateChannel ParseOrStable(string? value)
    {
        if (string.Equals(value?.Trim(), nameof(UpdateChannel.Preview), StringComparison.OrdinalIgnoreCase))
            return UpdateChannel.Preview;

        return UpdateChannel.Stable;
    }

    /// <summary>Returns the persisted form of <paramref name="channel"/> (its member name).</summary>
    /// <param name="channel">The channel to persist.</param>
    /// <returns><c>"Stable"</c> or <c>"Preview"</c>.</returns>
    public static string ToPersistedValue(UpdateChannel channel) =>
        channel == UpdateChannel.Preview ? nameof(UpdateChannel.Preview) : nameof(UpdateChannel.Stable);
}
