using System.Collections.Generic;
using Jellyfin.Plugin.Watchorderfin.Seerr;

namespace Jellyfin.Plugin.Watchorderfin;

/// <summary>
/// One entry of a watch order.
/// </summary>
public sealed class WatchOrderEntry
{
    /// <summary>
    /// Gets or sets the kind: movie, episode or anime (one AniList entry: a season, movie, OVA...).
    /// </summary>
    public string Kind { get; set; } = "movie";

    /// <summary>
    /// Gets or sets the AniList id (anime only).
    /// </summary>
    public int? AniListId { get; set; }

    /// <summary>
    /// Gets or sets the display title.
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the TMDB id: the movie for movies, the series for episodes.
    /// </summary>
    public int TmdbId { get; set; }

    /// <summary>
    /// Gets or sets the season number (episodes only).
    /// </summary>
    public int? Season { get; set; }

    /// <summary>
    /// Gets or sets the episode number (episodes only).
    /// </summary>
    public int? Episode { get; set; }

    /// <summary>
    /// Gets or sets the heading the entry is listed under (e.g. a story arc).
    /// </summary>
    public string? Group { get; set; }

    /// <summary>
    /// Gets or sets AniList ids this entry is related to, closest first (parent, prequel, sequel...). Not sent to the client.
    /// </summary>
    internal IReadOnlyList<int> RelatedAniListIds { get; set; } = [];

    /// <summary>
    /// Gets or sets the Jellyfin item id, or null when the item is not in the library.
    /// </summary>
    public string? JellyfinId { get; set; }

    /// <summary>
    /// Gets or sets the line reference (e.g. <c>tmdb:tv:1399 S01</c>) of manual and curated entries, so they can be copied.
    /// </summary>
    public string? Ref { get; set; }

    /// <summary>
    /// Gets or sets TMDB's id of the episode, used when the library numbers it differently; not sent to the client.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? TmdbEpisodeId { get; set; }

    /// <summary>
    /// Gets or sets a short note shown next to the title, e.g. "opcional" or "canon + filler".
    /// </summary>
    public string? Note { get; set; }

    /// <summary>
    /// Gets or sets whether the user has watched the entry (a series or season: every regular episode); null when the
    /// entry is not in the library.
    /// </summary>
    public bool? Played { get; set; }

    /// <summary>
    /// Gets or sets what to ask Seerr for; set only for entries missing from the library when Seerr is configured.
    /// </summary>
    public SeerrRequest? Request { get; set; }
}
