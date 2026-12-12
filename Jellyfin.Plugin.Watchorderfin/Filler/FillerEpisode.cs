namespace Jellyfin.Plugin.Watchorderfin.Filler;

/// <summary>
/// One episode of an AnimeFillerList show.
/// </summary>
/// <param name="Number">Absolute episode number.</param>
/// <param name="Title">Episode title.</param>
/// <param name="Type">manga_canon, anime_canon, mixed_canon/filler or filler.</param>
public sealed record FillerEpisode(int Number, string Title, string Type)
{
    /// <summary>
    /// Gets a value indicating whether the episode is pure filler.
    /// </summary>
    public bool IsFiller => Type == "filler";

    /// <summary>
    /// Gets a value indicating whether the episode mixes canon and filler.
    /// </summary>
    public bool IsMixed => Type.StartsWith("mixed", System.StringComparison.Ordinal);
}
