using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Watchorderfin.Anime;
using Jellyfin.Plugin.Watchorderfin.Configuration;
using Jellyfin.Plugin.Watchorderfin.Manual;
using Jellyfin.Plugin.Watchorderfin.Seerr;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Watchorderfin;

/// <content>
/// Manual (admin-written) orders.
/// </content>
public partial class WatchOrderService
{
    private const string InvalidLine = "Formato não reconhecido";

    /// <summary>
    /// Builds a manual order for the admin preview, with the problem of each line.
    /// </summary>
    /// <param name="manual">The order as typed in the config page.</param>
    /// <param name="user">The user the library is resolved for.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The order and, per entry, the library item (or null) and an error message (or null).</returns>
    public async Task<(WatchOrder Order, List<(BaseItem? Item, string? Error)> Lines)> PreviewManualAsync(ManualOrder manual, User user, CancellationToken cancellationToken)
        => BuildManual(manual, user, await _animeIds.GetAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Finds what an imdb: line outside the library or a title-only line may be, for the admin to confirm.
    /// </summary>
    /// <param name="line">The parsed line.</param>
    /// <param name="inLibrary">Whether the line already matched a library item.</param>
    /// <param name="user">The admin.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Up to 5 candidates; empty when there is nothing to confirm.</returns>
    internal async Task<List<ManualSearchResult>> CandidatesAsync(ManualLine line, bool inLibrary, User user, CancellationToken cancellationToken)
    {
        if (line.Source == "imdb" && !inLibrary)
        {
            var found = await _tmdb.GetAsync($"find/{line.Id}?external_source=imdb_id", cancellationToken).ConfigureAwait(false);
            var result = new List<ManualSearchResult>();
            foreach (var (array, type) in new[] { ("movie_results", "movie"), ("tv_results", "tv") })
            {
                if (found?.TryGetProperty(array, out var hits) == true && hits.EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } hit)
                {
                    var id = hit.GetProperty("id").GetInt32();
                    var date = Text(hit, type == "movie" ? "release_date" : "first_air_date");
                    var title = Text(hit, type == "movie" ? "title" : "name") ?? "?";
                    result.Add(new ManualSearchResult(
                        string.Create(CultureInfo.InvariantCulture, $"tmdb:{type}:{id}"),
                        date is { Length: >= 4 } ? $"{title} ({date[..4]})" : title,
                        "TMDB",
                        null,
                        Id(FindByTmdb(type == "movie" ? BaseItemKind.Movie : BaseItemKind.Series, id, user))));
                }
            }

            return result;
        }

        if (line.Source != "title")
        {
            return [];
        }

        // "Name (2008)": search the name, put hits from that year first
        var year = TitleYear().Match(line.Id);
        var query = year.Success ? line.Id[..year.Index].Trim() : line.Id;
        var hitsByName = await SearchExternalAsync(query, user, cancellationToken).ConfigureAwait(false);
        return hitsByName
            .OrderBy(h => year.Success && h.Title.EndsWith($"({year.Groups[1].Value})", StringComparison.Ordinal) ? 0 : 1)
            .Take(5)
            .ToList();
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\((\d{4})\)\s*$")]
    private static partial System.Text.RegularExpressions.Regex TitleYear();

    private (WatchOrder Order, List<(BaseItem? Item, string? Error)> Lines) BuildManual(ManualOrder manual, User user, AnimeIdMap.Lookup? animeIds, string source = "Manual")
    {
        ArgumentNullException.ThrowIfNull(manual);
        var lines = new List<(BaseItem? Item, string? Error)>();
        var entries = new List<WatchOrderEntry>();

        foreach (var line in ManualOrderParser.Parse(manual.Entries))
        {
            var found = line.Source is null ? null : FindManual(line, user, animeIds);
            var error = line.Source is null
                ? InvalidLine
                : found is null ? "Não está na biblioteca" : null;
            lines.Add((found, error));
            entries.Add(new WatchOrderEntry
            {
                Kind = "item",
                Title = line.Title ?? (found is null ? line.Text : Describe(found)),
                JellyfinId = Id(found),
                Request = found is null ? ManualRequest(line, animeIds) : null,
                Ref = line.Source is null ? null : line.Text.Split('|')[0].Trim(),
                Note = line.Note,
            });
        }

        var name = string.IsNullOrWhiteSpace(manual.Name) ? "Ordem manual" : manual.Name;
        return (new WatchOrder(source.ToLowerInvariant() + "-" + manual.Id, name, source, entries), lines);
    }

    /// <summary>
    /// Gets the playlists <paramref name="user"/> owns (an admin can see everyone's, e.g. per-user watchlists).
    /// </summary>
    /// <param name="user">The user.</param>
    /// <returns>Id and name of each playlist.</returns>
    public IEnumerable<(string Id, string Name)> GetOwnPlaylists(User user)
        => _library.GetItemList(new InternalItemsQuery(user) { IncludeItemTypes = [BaseItemKind.Playlist], Recursive = true })
            .OfType<Playlist>()
            // empty ones are skipped: nothing to import, and some plugins leave dozens of empty "watchlist" playlists behind
            .Where(p => p.OwnerUserId == user.Id && p.LinkedChildren.Length > 0)
            .OrderBy(p => p.SortName, StringComparer.OrdinalIgnoreCase)
            .Select(p => (Id(p)!, p.Name));

    /// <summary>
    /// Searches TMDB and AniList, for adding to a manual order what the library does not have.
    /// </summary>
    /// <param name="query">Search text.</param>
    /// <param name="user">The admin searching (library matches are resolved for them).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The results, each with the line to store and, when it is in the library, its id.</returns>
    public async Task<List<ManualSearchResult>> SearchExternalAsync(string query, User user, CancellationToken cancellationToken)
    {
        var results = new List<ManualSearchResult>();
        var animeIds = await _animeIds.GetAsync(cancellationToken).ConfigureAwait(false);

        var tmdb = await _tmdb.GetAsync($"search/multi?query={Uri.EscapeDataString(query)}", cancellationToken).ConfigureAwait(false);
        if (tmdb?.TryGetProperty("results", out var hits) == true)
        {
            foreach (var hit in hits.EnumerateArray().Take(10))
            {
                var type = Text(hit, "media_type");
                if (type is not ("movie" or "tv"))
                {
                    continue;
                }

                var id = hit.GetProperty("id").GetInt32();
                var title = Text(hit, type == "movie" ? "title" : "name") ?? "?";
                var year = Text(hit, type == "movie" ? "release_date" : "first_air_date") is { Length: >= 4 } date ? date[..4] : null;
                var poster = Text(hit, "poster_path");
                // anime libraries (Shokofin) have no TMDB ids: fall back to the anime mapping
                var anime = type == "movie" ? animeIds?.ByTmdbMovie(id) : animeIds?.ByTmdbTv(id, null);
                var inLibrary = FindByTmdb(type == "movie" ? BaseItemKind.Movie : BaseItemKind.Series, id, user)
                    ?? (anime is null ? null : FindAnime(anime.AniList, animeIds, user));
                results.Add(new ManualSearchResult(
                    string.Create(CultureInfo.InvariantCulture, $"tmdb:{type}:{id}"),
                    year is null ? title : $"{title} ({year})",
                    $"TMDB · {(type == "movie" ? "Filme" : "Série")}",
                    poster is null ? null : "https://image.tmdb.org/t/p/w92" + poster,
                    Id(inLibrary)));
            }
        }

        try
        {
            foreach (var media in await _aniList.SearchAsync(query, cancellationToken).ConfigureAwait(false))
            {
                var id = media.GetProperty("id").GetInt32();
                var titles = media.GetProperty("title");
                var title = Text(titles, "romaji") ?? Text(titles, "english") ?? "?";
                var year = media.GetProperty("startDate").TryGetProperty("year", out var y) && y.ValueKind == JsonValueKind.Number ? y.GetInt32().ToString(CultureInfo.InvariantCulture) : null;
                results.Add(new ManualSearchResult(
                    string.Create(CultureInfo.InvariantCulture, $"anilist:{id}"),
                    year is null ? title : $"{title} ({year})",
                    $"AniList · {Text(media, "format") ?? "Anime"}",
                    media.TryGetProperty("coverImage", out var cover) ? Text(cover, "medium") : null,
                    Id(FindAnime(id, animeIds, user))));
            }
        }
        catch (System.Net.Http.HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Watchorderfin: AniList search failed");
        }

        return results;
    }

    /// <summary>
    /// Gets the line a manual order stores for a library item, preferring ids that survive a library rebuild
    /// (TMDB, AniDB) over the Jellyfin item id.
    /// </summary>
    /// <param name="itemId">The library item.</param>
    /// <param name="user">The admin editing the order.</param>
    /// <returns>The reference and a display title, or null when the item is not visible.</returns>
    public (string Ref, string Title)? GetManualRef(Guid itemId, User user)
    {
        var item = _library.GetItemById(itemId);
        if (item is null || !item.IsVisible(user))
        {
            return null;
        }

        var series = (item as Episode)?.Series ?? (item as Season)?.Series;
        var tmdb = Int(item.GetProviderId(MetadataProvider.Tmdb));
        var seriesTmdb = Int(series?.GetProviderId(MetadataProvider.Tmdb));
        var aniDb = Int(item.GetProviderId(AniDbProvider));
        var seriesIsAnime = series?.GetProviderId(AniDbProvider) is not null;
        var reference = item switch
        {
            Movie when tmdb is int id => $"tmdb:movie:{id}",
            Series when aniDb is int id => $"anidb:{id}",
            Series when tmdb is int id => $"tmdb:tv:{id}",
            Season when aniDb is int id => $"anidb:{id}",
            Season { IndexNumber: int s } when seriesTmdb is int id => $"tmdb:tv:{id} S{s:00}",

            // a Shokofin episode's AniDB id is an episode id, which the order format cannot express
            Episode { ParentIndexNumber: int s, IndexNumber: int e } when seriesTmdb is int id && !seriesIsAnime => $"tmdb:tv:{id} S{s:00}E{e:00}",
            _ => "jellyfin:" + Id(item),
        };
        return (reference, Describe(item));
    }

    private static string? Text(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? Id(BaseItem? item) => item?.Id.ToString("N", CultureInfo.InvariantCulture);

    private static string Describe(BaseItem item) => item switch
    {
        Episode e => string.Create(CultureInfo.InvariantCulture, $"{e.SeriesName} S{e.ParentIndexNumber ?? 0:00}E{e.IndexNumber ?? 0:00} - {e.Name}"),
        Season s => $"{s.SeriesName} - {s.Name}",
        _ when item.ProductionYear is int year => string.Create(CultureInfo.InvariantCulture, $"{item.Name} ({year})"),
        _ => item.Name,
    };

    // the item, its season and its series: an order containing any of them is about this page
    private static HashSet<Guid> Lineage(BaseItem item) => item switch
    {
        Episode e => [e.Id, e.SeasonId, e.SeriesId],
        Season s => [s.Id, s.SeriesId],
        _ => [item.Id],
    };

    private List<WatchOrder> GetManualOrders(BaseItem item, User user, AnimeIdMap.Lookup? animeIds, IReadOnlyList<ManualOrder> curated)
    {
        var orders = new List<WatchOrder>();
        var lineage = Lineage(item);
        var all = (Plugin.Instance?.Configuration.ManualOrders ?? []).Select(m => (Order: m, Source: "Manual"))
            .Concat(curated.Select(c => (Order: c, Source: "Curadoria")));

        // shortcut: every configured order is resolved on every page view; cache per order if admins write hundreds
        foreach (var (manual, source) in all)
        {
            var (order, lines) = BuildManual(manual, user, animeIds, source);
            if (lines.Any(l => l.Item is not null && (lineage.Contains(l.Item.Id) || Lineage(l.Item).Contains(item.Id))))
            {
                // unparseable lines only matter in the editor's preview
                var valid = order.Entries.Where((_, i) => lines[i].Error != InvalidLine).ToList();
                orders.Add(order with { Entries = valid });
            }
        }

        return orders;
    }

    private BaseItem? FindManual(ManualLine line, User user, AnimeIdMap.Lookup? animeIds)
    {
        var number = int.TryParse(line.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        switch (line.Source)
        {
            case "jellyfin":
                var item = _library.GetItemById(Guid.Parse(line.Id));
                return item is not null && item.IsVisible(user) ? item : null;
            case "tmdb-movie":
                return FindByTmdb(BaseItemKind.Movie, number, user);
            case "tmdb-tv":
                if (line.Episode is int episode && line.Season is int s)
                {
                    return LoadEpisodes(number, user).GetValueOrDefault(EpisodeKey(s, episode));
                }

                var series = FindByTmdb(BaseItemKind.Series, number, user);
                return series is null || line.Season is null ? series : FindSeason(series, line.Season.Value, user);
            case "anilist":
                return FindAnime(number, animeIds, user);
            case "imdb":
                return _library.GetItemList(new InternalItemsQuery(user)
                {
                    IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
                    Recursive = true,
                    HasAnyProviderId = new Dictionary<string, string> { [MetadataProvider.Imdb.ToString()] = line.Id },
                }) is [var byImdb, ..] ? byImdb : null;
            case "anidb":
                return animeIds?.ByAniDb(number) is { } mapped
                    ? FindAnime(mapped.AniList, animeIds, user)
                    : _library.GetItemList(new InternalItemsQuery(user)
                    {
                        IncludeItemTypes = [BaseItemKind.Series, BaseItemKind.Movie, BaseItemKind.Season],
                        Recursive = true,
                        HasAnyProviderId = new Dictionary<string, string> { [AniDbProvider] = line.Id },
                    }).MinBy(i => i switch { Series => 0, Season => 2, _ => 1 });
            default:
                return null;
        }
    }

    private static SeerrRequest? ManualRequest(ManualLine line, AnimeIdMap.Lookup? animeIds)
    {
        var number = int.TryParse(line.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        return line.Source switch
        {
            "tmdb-movie" => SeerrRequest.Create("movie", number),
            "tmdb-tv" => SeerrRequest.Create("tv", number, line.Season),
            "anilist" => AnimeRequest(animeIds?.ByAniList(number)),
            "anidb" => AnimeRequest(animeIds?.ByAniDb(number)),
            _ => null,
        };
    }

    private BaseItem? FindSeason(BaseItem series, int number, User user)
        => _library.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Season],
            ParentId = series.Id,
            IndexNumber = number,
        }) is [var season, ..] ? season : null;
}
