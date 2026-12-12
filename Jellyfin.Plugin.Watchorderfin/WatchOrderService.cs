using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Watchorderfin.Tmdb;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Watchorderfin;

/// <summary>
/// Finds the watch orders of a library item and links each entry to the library.
/// </summary>
public class WatchOrderService
{
    // a show can have many episode groups; fetching each costs one TMDB call
    private const int MaxEpisodeGroups = 10;

    private readonly TmdbClient _tmdb;
    private readonly ILibraryManager _library;

    /// <summary>
    /// Initializes a new instance of the <see cref="WatchOrderService"/> class.
    /// </summary>
    /// <param name="tmdb">TMDB client.</param>
    /// <param name="library">Library manager.</param>
    public WatchOrderService(TmdbClient tmdb, ILibraryManager library)
    {
        _tmdb = tmdb;
        _library = library;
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
        switch (item)
        {
            case Movie or BoxSet:
                var collection = await GetCollectionAsync(item, cancellationToken).ConfigureAwait(false);
                if (collection is not null)
                {
                    orders.Add(collection);
                }

                break;
            case Series or Season or Episode:
                var series = item as Series ?? (item as Season)?.Series ?? ((Episode)item).Series;
                if (series is not null && TryTmdbId(series, out var seriesId))
                {
                    orders.AddRange(await GetEpisodeGroupsAsync(seriesId, cancellationToken).ConfigureAwait(false));
                }

                break;
        }

        foreach (var order in orders)
        {
            Resolve(order, user);
        }

        return orders;
    }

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

    private void Resolve(WatchOrder order, User user)
    {
        // episodes of the same series are loaded once, keyed by (season, episode)
        var episodesBySeries = new Dictionary<int, Dictionary<(int Season, int Episode), BaseItem>>();
        foreach (var entry in order.Entries)
        {
            if (entry.Kind == "movie")
            {
                entry.JellyfinId = FindByTmdb(BaseItemKind.Movie, entry.TmdbId, user)?.Id.ToString("N", CultureInfo.InvariantCulture);
                continue;
            }

            if (!episodesBySeries.TryGetValue(entry.TmdbId, out var episodes))
            {
                episodes = LoadEpisodes(entry.TmdbId, user);
                episodesBySeries[entry.TmdbId] = episodes;
            }

            if (entry.Season is int s && entry.Episode is int e && episodes.TryGetValue((s, e), out var ep))
            {
                entry.JellyfinId = ep.Id.ToString("N", CultureInfo.InvariantCulture);
            }
        }
    }

    private BaseItem? FindByTmdb(BaseItemKind kind, int tmdbId, User user)
        => _library.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [kind],
            Recursive = true,
            HasAnyProviderId = new Dictionary<string, string> { [nameof(MetadataProvider.Tmdb)] = tmdbId.ToString(CultureInfo.InvariantCulture) },
            Limit = 1,
        }) is [var first, ..] ? first : null;

    private Dictionary<(int Season, int Episode), BaseItem> LoadEpisodes(int seriesTmdbId, User user)
    {
        var map = new Dictionary<(int Season, int Episode), BaseItem>();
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
            if (ep.ParentIndexNumber is not int season || ep.IndexNumber is not int first)
            {
                continue;
            }

            // a multi-episode file (S01E01-E02) answers for every number it covers
            for (var n = first; n <= (ep.IndexNumberEnd ?? first); n++)
            {
                map.TryAdd((season, n), ep);
            }
        }

        return map;
    }
}
