using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Watchorderfin.Anime;
using Jellyfin.Plugin.Watchorderfin.Curated;
using Jellyfin.Plugin.Watchorderfin.Filler;
using Jellyfin.Plugin.Watchorderfin.Seerr;
using Jellyfin.Plugin.Watchorderfin.Tmdb;
using Jellyfin.Plugin.Watchorderfin.Wikidata;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Watchorderfin;

/// <summary>
/// Finds the watch orders of a library item and links each entry to the library.
/// </summary>
public partial class WatchOrderService
{
    // a show can have many episode groups; fetching each costs one TMDB call
    private const int MaxEpisodeGroups = 10;

    // provider ids set by Shokofin (AniDB) and the AniList metadata plugin
    private const string AniDbProvider = "AniDB";
    private const string AniListProvider = "AniList";
    private const string ShokoSeriesProvider = "Shoko Series";

    private readonly TmdbClient _tmdb;
    private readonly AniListClient _aniList;
    private readonly AnimeSources _animeSources;
    private readonly AnimeIdMap _animeIds;
    private readonly CuratedOrders _curated;
    private readonly WikidataOrders _wikidata;
    private readonly FillerList _filler;
    private readonly ILibraryManager _library;
    private readonly IUserDataManager _userData;
    private readonly ILogger<WatchOrderService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="WatchOrderService"/> class.
    /// </summary>
    /// <param name="tmdb">TMDB client.</param>
    /// <param name="aniList">AniList client.</param>
    /// <param name="animeSources">Anime relations with fallbacks.</param>
    /// <param name="animeIds">Anime id mapping.</param>
    /// <param name="curated">Curated orders.</param>
    /// <param name="wikidata">Wikidata series orders.</param>
    /// <param name="filler">AnimeFillerList scraper.</param>
    /// <param name="library">Library manager.</param>
    /// <param name="userData">User data, for what was watched.</param>
    /// <param name="logger">Logger.</param>
    public WatchOrderService(TmdbClient tmdb, AniListClient aniList, AnimeSources animeSources, AnimeIdMap animeIds, CuratedOrders curated, WikidataOrders wikidata, FillerList filler, ILibraryManager library, IUserDataManager userData, ILogger<WatchOrderService> logger)
    {
        _tmdb = tmdb;
        _aniList = aniList;
        _animeSources = animeSources;
        _animeIds = animeIds;
        _curated = curated;
        _wikidata = wikidata;
        _filler = filler;
        _library = library;
        _userData = userData;
        _logger = logger;
    }

    /// <summary>
    /// Gets the watch orders for an item, resolved against what <paramref name="user"/> can see.
    /// </summary>
    /// <param name="item">The item whose details page is open.</param>
    /// <param name="user">The user asking.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The orders; empty when none is known.</returns>
    public async Task<IReadOnlyList<WatchOrder>> GetOrdersAsync(BaseItem item, User user, CancellationToken cancellationToken)
    {
        var orders = new List<WatchOrder>();
        var config = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        var animeIds = await _animeIds.GetAsync(cancellationToken).ConfigureAwait(false);
        if (config.EnableAniList && animeIds is not null && FindAniListId(item, animeIds) is int aniListId)
        {
            try
            {
                var anime = await AnimeOrders.BuildAsync(aniListId, ids => _animeSources.GetMediaAsync(ids, animeIds, cancellationToken)).ConfigureAwait(false);
                if (anime is not null)
                {
                    orders.Add(anime);
                }
            }
            catch (System.Net.Http.HttpRequestException ex)
            {
                // AniList down or rate limited: still answer with the TMDB orders
                _logger.LogWarning(ex, "Watchorderfin: AniList request failed for {AniListId}", aniListId);
            }
        }

        switch (item)
        {
            case Movie or BoxSet when config.EnableTmdbCollections:
                var collection = await GetCollectionAsync(item, cancellationToken).ConfigureAwait(false);
                if (collection is not null)
                {
                    orders.Add(collection);
                }

                break;
            case Series or Season or Episode when config.EnableTmdbEpisodeGroups:
                var series = item as Series ?? (item as Season)?.Series ?? ((Episode)item).Series;
                if (series is not null && TryTmdbId(series, out var seriesId))
                {
                    orders.AddRange(await GetEpisodeGroupsAsync(seriesId, cancellationToken).ConfigureAwait(false));
                }

                break;
        }

        if (config.EnableWikidata)
        {
            await AddWikidataAsync(item, orders, cancellationToken).ConfigureAwait(false);
        }

        foreach (var order in orders)
        {
            Resolve(order, user, animeIds);
        }

        if (config.EnableFillerList)
        {
            await AddFillerAsync(item, user, orders, cancellationToken).ConfigureAwait(false);
        }

        // admin-written orders come first: they exist because the automatic ones were not enough
        var curated = await _curated.GetAsync(cancellationToken).ConfigureAwait(false);
        orders.InsertRange(0, GetManualOrders(item, user, animeIds, curated));
        if (!SeerrClient.Enabled)
        {
            foreach (var entry in orders.SelectMany(o => o.Entries))
            {
                entry.Request = null;
            }
        }

        SetPlayed(orders.SelectMany(o => o.Entries).ToList(), user);
        return orders;
    }

    private void SetPlayed(List<WatchOrderEntry> entries, User user)
    {
        var items = entries
            .Where(e => e.JellyfinId is not null)
            .Select(e => e.JellyfinId!)
            .Distinct()
            .Select(id => _library.GetItemById(Guid.Parse(id)))
            .OfType<BaseItem>()
            .ToDictionary(i => i.Id.ToString("N", CultureInfo.InvariantCulture));
        var leaves = items.Values.Where(i => i is not (Series or Season)).ToList();
        var data = leaves.Count == 0 ? [] : _userData.GetUserDataBatch(leaves, user);
        var played = new Dictionary<string, bool>();
        foreach (var (id, item) in items)
        {
            played[id] = item is Series or Season
                ? AllEpisodesPlayed(item, user)
                : data.TryGetValue(item.Id, out var d) && d.Played;
        }

        foreach (var entry in entries)
        {
            entry.Played = entry.JellyfinId is not null && played.TryGetValue(entry.JellyfinId, out var p) ? p : null;

            // an anime entry linked to a whole series stands for its first season (Shokofin gives both the same id)
            if (entry.AniListId is not null && entry.Played == false && items[entry.JellyfinId!] is Series series
                && FirstSeason(series, user) is { } first)
            {
                entry.Played = AllEpisodesPlayed(first, user);
            }
        }
    }

    private BaseItem? FirstSeason(Series series, User user)
        => _library.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Season],
            ParentId = series.Id,
        }).Where(s => s.IndexNumber > 0).MinBy(s => s.IndexNumber);

    // a series or season counts as watched when it has regular episodes and none is unwatched (specials do not count)
    private bool AllEpisodesPlayed(BaseItem parent, User user)
    {
        InternalItemsQuery Query(bool? isPlayed) => new(user)
        {
            IncludeItemTypes = [BaseItemKind.Episode],
            AncestorIds = [parent.Id],
            Recursive = true,
            IsVirtualItem = false,
            ParentIndexNumberNotEquals = 0,
            IsPlayed = isPlayed,
            Limit = 1,
        };

        return _library.GetItemList(Query(false)).Count == 0 && _library.GetItemList(Query(null)).Count > 0;
    }

    private async Task AddWikidataAsync(BaseItem item, List<WatchOrder> orders, CancellationToken cancellationToken)
    {
        var series = item as Series ?? (item as Season)?.Series ?? (item as Episode)?.Series;
        var (type, target) = item is Movie ? ("movie", item) : ("tv", (BaseItem?)series);
        if (target is null || !TryTmdbId(target, out var tmdbId))
        {
            return;
        }

        try
        {
            var collections = orders.Where(o => o.Source == "TMDB collection").Select(o => o.Entries.Select(e => e.TmdbId).ToHashSet()).ToList();

            // a Wikidata series with the same movies as the TMDB collection adds nothing
            orders.AddRange((await _wikidata.GetAsync(type, tmdbId, cancellationToken).ConfigureAwait(false))
                .Where(w => !collections.Any(c => w.Entries.All(e => e.Kind == "movie") && c.SetEquals(w.Entries.Select(e => e.TmdbId))))
                .Select(w => w with { Entries = w.Entries.Select(Clone).ToList() }));
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or System.Text.Json.JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Watchorderfin: Wikidata request failed for {Type} {TmdbId}", type, tmdbId);
        }
    }

    private async Task AddFillerAsync(BaseItem item, User user, List<WatchOrder> orders, CancellationToken cancellationToken)
    {
        var series = item as Series ?? (item as Season)?.Series ?? (item as Episode)?.Series;
        if (series is null)
        {
            return;
        }

        try
        {
            if (await _filler.FindAsync([series.Name, series.OriginalTitle], cancellationToken).ConfigureAwait(false) is not var (show, episodes)
                || !episodes.Any(e => e.IsFiller))
            {
                return;
            }

            // the site numbers episodes absolutely: count the library's regular episodes in season order
            // shortcut: a file holding two episodes (IndexNumberEnd) shifts the count after it; handle it if a library has them
            var library = _library.GetItemList(new InternalItemsQuery(user)
            {
                IncludeItemTypes = [BaseItemKind.Episode],
                AncestorIds = [series.Id],
                Recursive = true,
            })
                .OfType<Episode>()
                .Where(e => e.ParentIndexNumber is > 0 && e.IndexNumber is not null)
                .OrderBy(e => e.ParentIndexNumber)
                .ThenBy(e => e.IndexNumber)
                .ToList();
            var entries = episodes.Where(e => !e.IsFiller).Select(e => new WatchOrderEntry
            {
                Kind = "episode",
                Title = string.Create(CultureInfo.InvariantCulture, $"{e.Number}. {e.Title}"),
                Note = e.IsMixed ? "canon + filler" : null,
                JellyfinId = e.Number <= library.Count ? library[e.Number - 1].Id.ToString("N", CultureInfo.InvariantCulture) : null,
            }).ToList();
            orders.Add(new WatchOrder("filler-" + series.Id.ToString("N", CultureInfo.InvariantCulture), $"Sem filler: {show}", "AnimeFillerList", entries));
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Watchorderfin: AnimeFillerList request failed for {Series}", series.Name);
        }
    }

    // cached orders are shared between users: resolve a copy, never the cached entries
    private static WatchOrderEntry Clone(WatchOrderEntry e) => new()
    {
        Kind = e.Kind,
        AniListId = e.AniListId,
        Title = e.Title,
        TmdbId = e.TmdbId,
        Season = e.Season,
        Episode = e.Episode,
        Group = e.Group,
        RelatedAniListIds = e.RelatedAniListIds,
    };

    private static bool TryTmdbId(BaseItem item, out int id)
        => int.TryParse(item.GetProviderId(MetadataProvider.Tmdb), NumberStyles.None, CultureInfo.InvariantCulture, out id);

    private async Task<WatchOrder?> GetCollectionAsync(BaseItem item, CancellationToken cancellationToken)
    {
        if (!TryTmdbId(item, out var id))
        {
            return null;
        }

        // a BoxSet's TMDB id is already the collection id
        var collectionId = id;
        if (item is Movie)
        {
            var movie = await _tmdb.GetAsync($"movie/{id}", cancellationToken).ConfigureAwait(false);
            if (movie?.TryGetProperty("belongs_to_collection", out var c) != true || c.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                return null;
            }

            collectionId = c.GetProperty("id").GetInt32();
        }

        var collection = await _tmdb.GetAsync($"collection/{collectionId}", cancellationToken).ConfigureAwait(false);
        return collection is null ? null : TmdbOrders.FromCollection(collection.Value);
    }

    private async Task<List<WatchOrder>> GetEpisodeGroupsAsync(int seriesId, CancellationToken cancellationToken)
    {
        var orders = new List<WatchOrder>();
        var list = await _tmdb.GetAsync($"tv/{seriesId}/episode_groups", cancellationToken).ConfigureAwait(false);
        if (list?.TryGetProperty("results", out var results) != true)
        {
            return orders;
        }

        foreach (var result in results.EnumerateArray().Take(MaxEpisodeGroups))
        {
            var group = await _tmdb.GetAsync($"tv/episode_group/{result.GetProperty("id").GetString()}", cancellationToken).ConfigureAwait(false);
            if (group is not null)
            {
                orders.Add(TmdbOrders.FromEpisodeGroup(group.Value, seriesId));
            }
        }

        return orders;
    }

    private static int? Int(string? value)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : null;

    /// <summary>
    /// Finds the AniList id of an item: by AniDB id (Shokofin), AniList id, then TMDB id via the mapping.
    /// </summary>
    private static int? FindAniListId(BaseItem item, AnimeIdMap.Lookup ids)
    {
        // an episode's own AniDB id is an episode id; the anime is its season (or series)
        var target = item is Episode episode ? (BaseItem?)episode.Season ?? episode.Series : item;
        var series = target as Series ?? (target as Season)?.Series;
        foreach (var candidate in new[] { target, series })
        {
            if (candidate is null)
            {
                continue;
            }

            if (Int(candidate.GetProviderId(AniDbProvider)) is int aniDb && ids.ByAniDb(aniDb) is { } byAniDb)
            {
                return byAniDb.AniList;
            }

            if (Int(candidate.GetProviderId(AniListProvider)) is int aniList)
            {
                return aniList;
            }
        }

        return target switch
        {
            Movie when TryTmdbId(target, out var movie) => ids.ByTmdbMovie(movie)?.AniList,
            Season season when season.Series is not null && TryTmdbId(season.Series, out var tv) => ids.ByTmdbTv(tv, season.IndexNumber)?.AniList,
            Series when TryTmdbId(target, out var tv) => ids.ByTmdbTv(tv, null)?.AniList,
            _ => null,
        };
    }

    private BaseItem? FindAnime(int aniListId, AnimeIdMap.Lookup? lookup, User user)
    {
        var ids = lookup?.ByAniList(aniListId);
        var providerIds = new Dictionary<string, string> { [AniListProvider] = aniListId.ToString(CultureInfo.InvariantCulture) };
        if (ids?.AniDb is int aniDb)
        {
            providerIds[AniDbProvider] = aniDb.ToString(CultureInfo.InvariantCulture);
        }

        // Shokofin gives a series and its first season the same AniDB id: prefer the series
        var byAnimeId = _library.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Series, BaseItemKind.Movie, BaseItemKind.Season],
            Recursive = true,
            HasAnyProviderId = providerIds,
        }).MinBy(i => i switch { Series => 0, Movie => 1, _ => 2 });
        if (byAnimeId is not null)
        {
            return byAnimeId;
        }

        if (ids?.TmdbMovie is int movie)
        {
            return FindByTmdb(BaseItemKind.Movie, movie, user);
        }

        if (ids?.TmdbTv is int tv && FindByTmdb(BaseItemKind.Series, tv, user) is Series series)
        {
            return (ids.TmdbSeason is int number
                ? _library.GetItemList(new InternalItemsQuery(user)
                {
                    IncludeItemTypes = [BaseItemKind.Season],
                    ParentId = series.Id,
                    IndexNumber = number,
                }) is [var season, ..] ? season : null
                : null) ?? series;
        }

        return null;
    }

    /// <summary>
    /// Finds where the specials of a library anime live: with Shokofin, its first special episode
    /// (matched by Shoko series id); otherwise the series' Specials season.
    /// </summary>
    private BaseItem? FindSpecials(BaseItem anime, User user)
    {
        var series = anime as Series ?? (anime as Season)?.Series;
        if (series is null)
        {
            return null;
        }

        var shokoSeries = anime.GetProviderId(ShokoSeriesProvider);
        if (!string.IsNullOrEmpty(shokoSeries))
        {
            return _library.GetItemList(new InternalItemsQuery(user)
            {
                IncludeItemTypes = [BaseItemKind.Episode],
                AncestorIds = [series.Id],
                ParentIndexNumber = 0,
                Recursive = true,
            })
            .Where(ep => ep.GetProviderId(ShokoSeriesProvider) == shokoSeries)
            .MinBy(ep => ep.IndexNumber ?? int.MaxValue);
        }

        // shortcut: without Shokofin we cannot tell which special is the OVA, so link the Specials season
        return _library.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Season],
            ParentId = series.Id,
            IndexNumber = 0,
        }) is [var specials, ..] ? specials : null;
    }

    private void Resolve(WatchOrder order, User user, AnimeIdMap.Lookup? animeIds)
    {
        // episodes of the same series are loaded once, keyed by (season, episode)
        var episodesBySeries = new Dictionary<int, Dictionary<string, BaseItem>>();
        foreach (var entry in order.Entries)
        {
            if (entry.AniListId is int aniListId)
            {
                var found = FindAnime(aniListId, animeIds, user);

                // AniList lists many OVAs/specials as their own anime; AniDB (and so Shokofin) files them
                // as specials of a related anime, so look in that anime's specials
                if (found is null && animeIds?.ByAniList(aniListId)?.AniDb is null)
                {
                    found = entry.RelatedAniListIds
                        .Select(related => FindAnime(related, animeIds, user))
                        .Where(related => related is not null)
                        .Select(related => FindSpecials(related!, user))
                        .FirstOrDefault(special => special is not null);
                }

                entry.JellyfinId = found?.Id.ToString("N", CultureInfo.InvariantCulture);
                entry.Request = found is null ? AnimeRequest(animeIds?.ByAniList(aniListId)) : null;
                continue;
            }

            if (entry.Kind == "series")
            {
                var found = FindByTmdb(BaseItemKind.Series, entry.TmdbId, user);
                entry.JellyfinId = found?.Id.ToString("N", CultureInfo.InvariantCulture);
                entry.Title = found is not null && entry.Title.StartsWith('(') ? found.Name : entry.Title;
                entry.Request = found is null ? SeerrRequest.Create("tv", entry.TmdbId) : null;
                continue;
            }

            if (entry.Kind == "movie")
            {
                entry.JellyfinId = FindByTmdb(BaseItemKind.Movie, entry.TmdbId, user)?.Id.ToString("N", CultureInfo.InvariantCulture);
                entry.Request = entry.JellyfinId is null ? SeerrRequest.Create("movie", entry.TmdbId) : null;
                continue;
            }

            // Seerr requests whole seasons; asking for one missing episode requests its season
            entry.Request = SeerrRequest.Create("tv", entry.TmdbId, entry.Season);

            if (!episodesBySeries.TryGetValue(entry.TmdbId, out var episodes))
            {
                episodes = LoadEpisodes(entry.TmdbId, user);
                episodesBySeries[entry.TmdbId] = episodes;
            }

            if ((entry.Season is int s && entry.Episode is int e && episodes.TryGetValue(EpisodeKey(s, e), out var ep))
                || (entry.TmdbEpisodeId is int tmdbEp && episodes.TryGetValue(TmdbEpisodeKey(tmdbEp), out ep)))
            {
                entry.JellyfinId = ep.Id.ToString("N", CultureInfo.InvariantCulture);
                entry.Request = null;
            }
        }
    }

    // shortcut: an anime whose mapping has a TMDB series but no season is not offered, to avoid requesting every season
    private static SeerrRequest? AnimeRequest(AnimeIds? ids)
        => ids?.TmdbMovie is int movie ? SeerrRequest.Create("movie", movie)
            : ids?.TmdbTv is int tv && ids.TmdbSeason is int season && !ids.TmdbSeasonUncertain ? SeerrRequest.Create("tv", tv, season)
            : null;

    private BaseItem? FindByTmdb(BaseItemKind kind, int tmdbId, User user)
        => _library.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [kind],
            Recursive = true,
            HasAnyProviderId = new Dictionary<string, string> { [nameof(MetadataProvider.Tmdb)] = tmdbId.ToString(CultureInfo.InvariantCulture) },
            Limit = 1,
        }) is [var first, ..] ? first : null;

    private static string EpisodeKey(int season, int episode) => string.Create(CultureInfo.InvariantCulture, $"S{season}E{episode}");

    private static string TmdbEpisodeKey(int id) => "tmdb:" + id.ToString(CultureInfo.InvariantCulture);

    // episodes by number (S1E2) and by TMDB episode id (tmdb:123), for orders whose numbering differs from the library
    private Dictionary<string, BaseItem> LoadEpisodes(int seriesTmdbId, User user)
    {
        var map = new Dictionary<string, BaseItem>();
        var series = FindByTmdb(BaseItemKind.Series, seriesTmdbId, user);
        if (series is null)
        {
            return map;
        }

        var episodes = _library.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Episode],
            AncestorIds = [series.Id],
            Recursive = true,
        });
        foreach (var ep in episodes.OfType<Episode>())
        {
            if (Int(ep.GetProviderId(MetadataProvider.Tmdb)) is int tmdbEp)
            {
                map.TryAdd(TmdbEpisodeKey(tmdbEp), ep);
            }

            if (ep.ParentIndexNumber is not int season || ep.IndexNumber is not int first)
            {
                continue;
            }

            // a multi-episode file (S01E01-E02) answers for every number it covers
            for (var n = first; n <= (ep.IndexNumberEnd ?? first); n++)
            {
                map.TryAdd(EpisodeKey(season, n), ep);
            }
        }

        return map;
    }
}
