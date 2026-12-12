using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Jellyfin.Plugin.Watchorderfin.Anime;
using Xunit;

namespace Jellyfin.Plugin.Watchorderfin.Tests;

public class AnimeTests
{
    private static string Media(int id, string title, int? year, string format, params (string Type, int Id)[] relations)
        => $$"""
            { "id": {{id}}, "format": "{{format}}", "title": { "romaji": "{{title}}" },
              "startDate": { "year": {{(year?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null")}}, "month": 1, "day": 1 },
              "relations": { "edges": [ {{string.Join(",", relations.Select(r => $$"""{ "relationType": "{{r.Type}}", "node": { "id": {{r.Id}}, "type": "ANIME" } }"""))}} ] } }
            """;

    private static Dictionary<int, JsonElement> Graph(params string[] media)
        => media.Select(m => JsonDocument.Parse(m).RootElement).ToDictionary(m => m.GetProperty("id").GetInt32());

    [Fact]
    public async Task Franchise_FollowsStoryRelations_SortedByDate()
    {
        var graph = Graph(
            Media(2, "S2", 2017, "TV", ("PREQUEL", 1), ("SEQUEL", 3)),
            Media(1, "S1", 2013, "TV", ("SEQUEL", 2), ("SPIN_OFF", 9), ("SIDE_STORY", 4)),
            Media(3, "Final", null, "TV", ("PREQUEL", 2)),
            Media(4, "OVA", 2014, "OVA", ("PARENT", 1)),
            Media(9, "Chibi", 2015, "ONA"));
        var calls = 0;

        var order = await AnimeOrders.BuildAsync(2, ids =>
        {
            calls++;
            return Task.FromResult<IReadOnlyList<JsonElement>>(ids.Where(graph.ContainsKey).Select(i => graph[i]).ToList());
        });

        Assert.NotNull(order);
        Assert.Equal([1, 4, 2, 3], order.Entries.Select(e => e.AniListId!.Value)); // spin-off 9 left out, undated last
        Assert.Equal("S1 (TV, 2013)", order.Entries[0].Title);
        Assert.Equal("Ordem de lançamento: S2", order.Name);
        Assert.Equal(3, calls); // one fetch per graph level
        Assert.Equal([1], order.Entries.Single(e => e.AniListId == 4).RelatedAniListIds); // OVA: parent first
        Assert.Equal([1, 3], order.Entries.Single(e => e.AniListId == 2).RelatedAniListIds); // prequel before sequel
    }

    [Fact]
    public async Task SingleAnime_HasNoOrder()
    {
        var graph = Graph(Media(1, "Solo", 2020, "MOVIE"));
        Assert.Null(await AnimeOrders.BuildAsync(1, _ => Task.FromResult<IReadOnlyList<JsonElement>>([graph[1]])));
    }

    [Fact]
    public void IdMap_ParsesAndLooksUp()
    {
        var lookup = AnimeIdMap.Parse(Encoding.UTF8.GetBytes("""
            [ { "anidb_id": 9541, "anilist_id": 16498, "themoviedb_id": { "tv": 1429 }, "season": { "tmdb": 1 } },
              { "anidb_id": 10944, "anilist_id": 20958, "themoviedb_id": { "tv": 1429 }, "season": { "tmdb": 2 } },
              { "anidb_id": 11134, "anilist_id": 21096 },
              { "anidb_id": 1 } ]
            """));

        Assert.Equal(16498, lookup.ByAniDb(9541)?.AniList);
        Assert.Equal(20958, lookup.ByTmdbTv(1429, 2)?.AniList);
        Assert.Equal(16498, lookup.ByTmdbTv(1429, null)?.AniList);
        Assert.Null(lookup.ByAniDb(1)); // no AniList id: skipped
        Assert.Null(lookup.ByAniList(21096)?.TmdbTv);
        Assert.False(lookup.ByAniList(16498)?.TmdbSeasonUncertain);
    }

    [Fact]
    public void IdMap_FlagsOneTmdbSeasonForSeveralTvdbSeasons()
    {
        // the mapping lists every Oshi no Ko season as TMDB season 1
        var lookup = AnimeIdMap.Parse(Encoding.UTF8.GetBytes("""
            [ { "anilist_id": 150672, "themoviedb_id": { "tv": 203737 }, "season": { "tvdb": 1, "tmdb": 1 } },
              { "anilist_id": 166531, "themoviedb_id": { "tv": 203737 }, "season": { "tvdb": 2, "tmdb": 1 } } ]
            """));

        Assert.True(lookup.ByAniList(166531)?.TmdbSeasonUncertain);
        Assert.Equal(1, lookup.ByAniList(166531)?.TmdbSeason); // still used to match the library
    }
}
