using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Watchorderfin.Anime;

/// <summary>
/// Builds an anime franchise's release order by walking AniList relations.
/// </summary>
internal static class AnimeOrders
{
    // safety net for huge franchises (Gundam, Lupin...)
    private const int MaxEntries = 60;

    // relations that stay inside one story; SPIN_OFF/CHARACTER/OTHER would pull in crossovers and whole universes
    private static readonly HashSet<string> _followed = ["PREQUEL", "SEQUEL", "PARENT", "SIDE_STORY"];

    private static readonly string?[] _relatedRank = ["PARENT", "PREQUEL", "SEQUEL", "SIDE_STORY"];

    private static readonly Dictionary<string, string> _formats = new()
    {
        ["TV"] = "TV",
        ["TV_SHORT"] = "TV curta",
        ["MOVIE"] = "Filme",
        ["SPECIAL"] = "Especial",
        ["OVA"] = "OVA",
        ["ONA"] = "ONA",
        ["MUSIC"] = "Clipe",
    };

    /// <summary>
    /// Walks the franchise of <paramref name="startId"/> and sorts it by start date.
    /// </summary>
    /// <param name="startId">AniList id of the anime the user opened.</param>
    /// <param name="fetch">Gets AniList media by id.</param>
    /// <returns>The order, or null when the franchise has a single entry.</returns>
    public static async Task<WatchOrder?> BuildAsync(int startId, Func<IReadOnlyCollection<int>, Task<IReadOnlyList<JsonElement>>> fetch)
    {
        var found = new Dictionary<int, JsonElement>();
        var frontier = new List<int> { startId };
        while (frontier.Count > 0 && found.Count < MaxEntries)
        {
            // one request per level of the relation graph, not per anime
            var next = new List<int>();
            foreach (var media in await fetch(frontier).ConfigureAwait(false))
            {
                var id = media.GetProperty("id").GetInt32();
                if (!found.TryAdd(id, media) || found.Count >= MaxEntries)
                {
                    continue;
                }

                foreach (var edge in media.GetProperty("relations").GetProperty("edges").EnumerateArray())
                {
                    var node = edge.GetProperty("node");
                    var related = node.GetProperty("id").GetInt32();
                    if (_followed.Contains(edge.GetProperty("relationType").GetString() ?? string.Empty)
                        && node.GetProperty("type").GetString() == "ANIME"
                        && !found.ContainsKey(related)
                        && !next.Contains(related))
                    {
                        next.Add(related);
                    }
                }
            }

            frontier = next;
        }

        if (found.Count < 2)
        {
            return null;
        }

        var entries = found.Values
            .OrderBy(StartKey)
            .ThenBy(m => m.GetProperty("id").GetInt32())
            .Select(m => new WatchOrderEntry
            {
                Kind = "anime",
                AniListId = m.GetProperty("id").GetInt32(),
                Title = Title(m),
                RelatedAniListIds = Related(m),
            })
            .ToList();
        var name = found.TryGetValue(startId, out var start) ? Name(start) : string.Empty;
        return new WatchOrder("anilist-" + startId.ToString(CultureInfo.InvariantCulture), $"Ordem de lançamento: {name}", "AniList relations", entries);
    }

    // closest relation first: an OVA's parent is the best place to look for it in the library
    private static int[] Related(JsonElement media)
        => media.GetProperty("relations").GetProperty("edges").EnumerateArray()
            .Where(e => e.GetProperty("node").GetProperty("type").GetString() == "ANIME")
            .Select(e => (Rank: Array.IndexOf(_relatedRank, e.GetProperty("relationType").GetString()), Id: e.GetProperty("node").GetProperty("id").GetInt32()))
            .Where(r => r.Rank >= 0)
            .OrderBy(r => r.Rank)
            .Select(r => r.Id)
            .ToArray();

    // yyyymmdd; unknown parts sort last inside their year, unknown year sorts last overall
    private static int StartKey(JsonElement media)
    {
        var d = media.GetProperty("startDate");
        return ((Part(d, "year") ?? 9999) * 10000) + ((Part(d, "month") ?? 99) * 100) + (Part(d, "day") ?? 99);
    }

    private static int? Part(JsonElement date, string name)
        => date.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static string Name(JsonElement media)
    {
        var t = media.GetProperty("title");
        return Str(t, "romaji") ?? Str(t, "english") ?? "?";
    }

    private static string Title(JsonElement media)
    {
        var details = new List<string>();
        if (media.TryGetProperty("format", out var f) && f.ValueKind == JsonValueKind.String)
        {
            var format = f.GetString()!;
            details.Add(_formats.GetValueOrDefault(format, format));
        }

        if (Part(media.GetProperty("startDate"), "year") is int year)
        {
            details.Add(year.ToString(CultureInfo.InvariantCulture));
        }

        return details.Count == 0 ? Name(media) : $"{Name(media)} ({string.Join(", ", details)})";
    }

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
