namespace Jellyfin.Plugin.Watchorderfin.Anime;

/// <summary>
/// The ids one anime has on each site, from the Fribb anime-lists mapping.
/// </summary>
/// <param name="AniList">AniList id.</param>
/// <param name="AniDb">AniDB id.</param>
/// <param name="TmdbTv">TMDB series id, when the anime is (part of) a TMDB series.</param>
/// <param name="TmdbMovie">TMDB movie id, when the anime is a movie.</param>
/// <param name="TmdbSeason">TMDB season number inside <paramref name="TmdbTv"/>.</param>
/// <param name="TmdbSeasonUncertain">Whether the mapping gives the same TMDB season to anime in different TVDB seasons.</param>
/// <param name="Mal">MyAnimeList id (Jikan).</param>
/// <param name="Kitsu">Kitsu id.</param>
internal sealed record AnimeIds(int AniList, int? AniDb, int? TmdbTv, int? TmdbMovie, int? TmdbSeason, bool TmdbSeasonUncertain = false, int? Mal = null, int? Kitsu = null);
