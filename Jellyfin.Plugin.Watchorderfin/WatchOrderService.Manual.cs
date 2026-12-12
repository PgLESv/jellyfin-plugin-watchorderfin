using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Watchorderfin.Anime;
using Jellyfin.Plugin.Watchorderfin.Configuration;
using Jellyfin.Plugin.Watchorderfin.Manual;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Playlists;

namespace Jellyfin.Plugin.Watchorderfin;

/// <content>
/// Manual (admin-written) orders.
/// </content>
public partial class WatchOrderService
{
    /// <summary>
    /// Builds a manual order for the admin preview, with the problem of each line.
    /// </summary>
    /// <param name="manual">The order as typed in the config page.</param>
    /// <param name="user">The user the library is resolved for.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The order and, per entry, the library item (or null) and an error message (or null).</returns>
    public async Task<(WatchOrder Order, List<(BaseItem? Item, string? Error)> Lines)> PreviewManualAsync(ManualOrder manual, User user, CancellationToken cancellationToken)
        => BuildManual(manual, user, await _animeIds.GetAsync(cancellationToken).ConfigureAwait(false));

    private (WatchOrder Order, List<(BaseItem? Item, string? Error)> Lines) BuildManual(ManualOrder manual, User user, AnimeIdMap.Lookup? animeIds)
    {
        ArgumentNullException.ThrowIfNull(manual);
        var lines = new List<(BaseItem? Item, string? Error)>();
        var entries = new List<WatchOrderEntry>();

        if (Guid.TryParse(manual.PlaylistId, out var playlistId) && playlistId != Guid.Empty)
        {
            if (_library.GetItemById(playlistId) is not Playlist playlist)
            {
                lines.Add((null, "Playlist não encontrada"));
                entries.Add(new WatchOrderEntry { Kind = "item", Title = manual.PlaylistId }); // keeps entries and lines aligned for the preview
            }
            else
            {
                foreach (var (_, child) in playlist.GetManageableItems())
                {
                    if (child.IsVisible(user))
                    {
                        lines.Add((child, null));
                        entries.Add(new WatchOrderEntry { Kind = "item", Title = Describe(child), JellyfinId = Id(child) });
                    }
                }
            }
        }
        else
        {
            foreach (var line in ManualOrderParser.Parse(manual.Entries))
            {
                var found = line.Source is null ? null : FindManual(line, user, animeIds);
                var error = line.Source is null
                    ? "Formato não reconhecido"
                    : found is null ? "Não está na biblioteca" : null;
                lines.Add((found, error));
                entries.Add(new WatchOrderEntry
                {
                    Kind = "item",
                    Title = line.Title ?? (found is null ? line.Text : Describe(found)),
                    JellyfinId = Id(found),
                });
            }
        }

        var name = string.IsNullOrWhiteSpace(manual.Name) ? "Ordem manual" : manual.Name;
        return (new WatchOrder("manual-" + manual.Id, name, "Manual", entries), lines);
    }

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

    private List<WatchOrder> GetManualOrders(BaseItem item, User user, AnimeIdMap.Lookup? animeIds)
    {
        var orders = new List<WatchOrder>();
        var lineage = Lineage(item);

        // shortcut: every configured order is resolved on every page view; cache per order if admins write hundreds
        foreach (var manual in Plugin.Instance?.Configuration.ManualOrders ?? [])
        {
            var (order, lines) = BuildManual(manual, user, animeIds);
            if (lines.Any(l => l.Item is not null && (lineage.Contains(l.Item.Id) || Lineage(l.Item).Contains(item.Id))))
            {
                orders.Add(order);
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
                    return LoadEpisodes(number, user).GetValueOrDefault((s, episode));
                }

                var series = FindByTmdb(BaseItemKind.Series, number, user);
                return series is null || line.Season is null ? series : FindSeason(series, line.Season.Value, user);
            case "anilist":
                return FindAnime(number, animeIds, user);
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

    private BaseItem? FindSeason(BaseItem series, int number, User user)
        => _library.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Season],
            ParentId = series.Id,
            IndexNumber = number,
        }) is [var season, ..] ? season : null;
}
