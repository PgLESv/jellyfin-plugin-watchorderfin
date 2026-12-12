namespace Jellyfin.Plugin.Watchorderfin.Seerr;

/// <summary>
/// What to ask Seerr for when an entry is not in the library.
/// </summary>
public sealed class SeerrRequest
{
    /// <summary>
    /// Gets or sets the media type: movie or tv.
    /// </summary>
    public string MediaType { get; set; } = "movie";

    /// <summary>
    /// Gets or sets the TMDB id of the movie or series.
    /// </summary>
    public int TmdbId { get; set; }

    /// <summary>
    /// Gets or sets the season to request (tv only); null asks for every season.
    /// </summary>
    public int? Season { get; set; }

    /// <summary>
    /// Builds a request, or null when Seerr cannot take it (unknown ids, specials).
    /// </summary>
    /// <param name="mediaType">movie or tv.</param>
    /// <param name="tmdbId">TMDB id.</param>
    /// <param name="season">Season number, tv only.</param>
    /// <returns>The request, or null.</returns>
    internal static SeerrRequest? Create(string mediaType, int? tmdbId, int? season = null)
        => tmdbId is int id && id > 0 && season is not 0
            ? new SeerrRequest { MediaType = mediaType, TmdbId = id, Season = mediaType == "tv" ? season : null }
            : null;
}
