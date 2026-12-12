using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Jellyfin.Plugin.Watchorderfin.Tmdb;

/// <summary>
/// Turns TMDB responses into watch orders. Pure functions, no I/O.
/// </summary>
internal static class TmdbOrders
{
    // TMDB episode group types: https://developer.themoviedb.org/reference/tv-series-episode-groups
    private static readonly Dictionary<int, string> _groupTypes = new()
    {
        [1] = "Original air date",
        [2] = "Absolute",
        [3] = "DVD",
        [4] = "Digital",
        [5] = "Story arc",
        [6] = "Production",
        [7] = "TV",
    };

    /// <summary>
    /// Builds the release order of a TMDB collection (<c>/collection/{id}</c>).
    /// </summary>
    /// <param name="collection">The collection JSON.</param>
    /// <returns>The order, or null when the collection has fewer than two movies.</returns>
    public static WatchOrder? FromCollection(JsonElement collection)
    {
        if (!collection.TryGetProperty("parts", out var parts) || parts.GetArrayLength() < 2)
        {
            return null;
        }

        var entries = parts.EnumerateArray()
            .Select(p => (Date: Str(p, "release_date"), Part: p))
            // movies without a date are usually unreleased: put them last
            .OrderBy(x => string.IsNullOrEmpty(x.Date) ? "9999" : x.Date, System.StringComparer.Ordinal)
            .Select(x => new WatchOrderEntry
            {
                Kind = "movie",
                TmdbId = x.Part.GetProperty("id").GetInt32(),
                Title = x.Date.Length >= 4 ? $"{Str(x.Part, "title")} ({x.Date[..4]})" : Str(x.Part, "title"),
            })
            .ToList();

        var id = collection.GetProperty("id").GetInt32().ToString(CultureInfo.InvariantCulture);
        return new WatchOrder("tmdb-collection-" + id, $"Ordem de lançamento: {Str(collection, "name")}", "TMDB collection", entries);
    }

    /// <summary>
    /// Builds an order from a TMDB episode group (<c>/tv/episode_group/{id}</c>).
    /// </summary>
    /// <param name="group">The episode group JSON.</param>
    /// <param name="seriesTmdbId">TMDB id of the series the group belongs to.</param>
    /// <returns>The order.</returns>
    public static WatchOrder FromEpisodeGroup(JsonElement group, int seriesTmdbId)
    {
        var entries = new List<WatchOrderEntry>();
        foreach (var sub in group.GetProperty("groups").EnumerateArray().OrderBy(g => Int(g, "order")))
        {
            var heading = Str(sub, "name");
            foreach (var ep in sub.GetProperty("episodes").EnumerateArray().OrderBy(e => Int(e, "order")))
            {
                int season = Int(ep, "season_number"), number = Int(ep, "episode_number");
                entries.Add(new WatchOrderEntry
                {
                    Kind = "episode",
                    TmdbId = seriesTmdbId,
                    Season = season,
                    Episode = number,
                    TmdbEpisodeId = ep.TryGetProperty("id", out var epId) && epId.ValueKind == JsonValueKind.Number ? epId.GetInt32() : null,
                    Group = heading,
                    Title = string.Create(CultureInfo.InvariantCulture, $"S{season:00}E{number:00} - {Str(ep, "name")}"),
                });
            }
        }

        var name = Str(group, "name");
        if (_groupTypes.TryGetValue(Int(group, "type"), out var type))
        {
            name += $" ({type})";
        }

        return new WatchOrder("tmdb-episode-group-" + Str(group, "id"), name, "TMDB episode group", entries);
    }

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

    private static int Int(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
}
