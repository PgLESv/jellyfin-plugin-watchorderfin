using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.Watchorderfin.Anime;
using Jellyfin.Plugin.Watchorderfin.Curated;
using Jellyfin.Plugin.Watchorderfin.Filler;
using Jellyfin.Plugin.Watchorderfin.Lists;
using Jellyfin.Plugin.Watchorderfin.Wikidata;
using Xunit;

namespace Jellyfin.Plugin.Watchorderfin.Tests;

public class SourcesTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    private static AnimeIdMap.Lookup Map() => AnimeIdMap.Parse(Encoding.UTF8.GetBytes("""
        [ { "anilist_id": 1735, "mal_id": 1735, "kitsu_id": 1555 },
          { "anilist_id": 20, "mal_id": 20, "kitsu_id": 11 },
          { "anilist_id": 1887, "mal_id": 1887, "kitsu_id": 1697 } ]
        """));

    [Fact]
    public void CuratedFileBecomesManualOrders()
    {
        var orders = CuratedOrders.Parse(Encoding.UTF8.GetBytes("""
            [ { "id": "sw", "name": "Star Wars", "entries": ["tmdb:movie:1893 | I", "tmdb:movie:1894 | II"] }, { "name": "sem id" } ]
            """));

        var order = Assert.Single(orders);
        Assert.Equal("sw", order.Id);
        Assert.Equal("tmdb:movie:1893 | I\ntmdb:movie:1894 | II", order.Entries);
    }

    [Fact]
    public void TraktItemsBecomeLinesByRank()
    {
        var lines = ListImporter.FromTrakt(Json("""
            [ { "rank": 2, "type": "episode", "show": { "title": "Loki", "year": 2021, "ids": { "tmdb": 84958 } }, "episode": { "season": 1, "number": 3, "title": "Lamentis" } },
              { "rank": 1, "type": "movie", "movie": { "title": "Iron Man", "year": 2008, "ids": { "tmdb": 1726 } } },
              { "rank": 3, "type": "person", "person": { "name": "x" } } ]
            """));

        Assert.Equal(["tmdb:movie:1726 | Iron Man (2008)", "tmdb:tv:84958 S01E03 | Loki (2021) S01E03 - Lamentis"], lines);
    }

    [Fact]
    public void MdbListItemsBecomeLinesByRank()
    {
        var lines = ListImporter.FromMdbList(Json("""
            { "movies": [ { "rank": 2, "id": 1726, "title": "Iron Man", "mediatype": "movie", "release_year": 2008 } ],
              "shows": [ { "rank": 1, "id": 84958, "title": "Loki", "mediatype": "show" } ] }
            """));

        Assert.Equal(["tmdb:tv:84958 | Loki", "tmdb:movie:1726 | Iron Man (2008)"], lines);
    }

    [Fact]
    public void WikidataSeriesOrderUsesOrdinalsAndSkipsUnreleased()
    {
        static string Row(string x, string movie, string ord, string date) => $$"""
            { "series": { "value": "http://www.wikidata.org/entity/Q642878" }, "seriesLabel": { "value": "MCU" },
              "x": { "value": "http://www.wikidata.org/entity/{{x}}" }, "xLabel": { "value": "{{x}}" }
              {{(movie.Length > 0 ? $", \"movie\": {{ \"value\": \"{movie}\" }}" : string.Empty)}}
              {{(ord.Length > 0 ? $", \"ord\": {{ \"value\": \"{ord}\" }}" : string.Empty)}}
              {{(date.Length > 0 ? $", \"d\": {{ \"value\": \"{date}\" }}" : string.Empty)}} }
            """;
        var json = Json($$"""{ "results": { "bindings": [ {{Row("Q2", "1724", "2", "2008-06-13")}}, {{Row("Q192724", "1726", "1", "2008-04-30")}}, {{Row("Q9", "1715017", "", "")}}, {{Row("Q10", "1003598", "40", "2999-12-17")}} ] } }""");

        var order = Assert.Single(WikidataOrders.Parse(json));
        Assert.Equal("Wikidata: MCU", order.Name);
        Assert.Equal([1726, 1724], order.Entries.Select(e => e.TmdbId));
        Assert.Equal("(sem título no Wikidata) (2008)", order.Entries[0].Title); // bare Q-id label
    }

    [Fact]
    public void FillerPagesAreParsed()
    {
        var index = FillerList.ParseIndex("""<a href="/shows/naruto-shippuden">Naruto Shippuden</a><a href="/shows/erased">ERASED (Boku Dake ga Inai Machi)</a>""");
        Assert.Contains(index, s => s.Slug == "naruto-shippuden" && s.Names.Contains(FillerList.Normalize("Naruto: Shippuuden")));
        Assert.Contains(index, s => s.Slug == "erased" && s.Names.Contains(FillerList.Normalize("Boku Dake ga Inai Machi")));

        var episodes = FillerList.ParseShow("""
            <tr class="manga_canon odd" id="eps-1"><td class="Number">1</td><td class="Title"><a href="/x">Homecoming</a></td><td class="Type"><span>Manga Canon</span></td></tr>
            <tr class="filler odd" id="eps-57"><td class="Number">57</td><td class="Title"><a href="/y" rel="nofollow">Robbed of Sleep</a></td></tr>
            <tr class="mixed_canon/filler even" id="eps-58"><td class="Number">58</td><td class="Title"><a href="/z">Rock &amp; Lee</a></td></tr>
            """);
        Assert.Equal([1, 57, 58], episodes.Select(e => e.Number));
        Assert.True(episodes[1].IsFiller);
        Assert.True(episodes[2].IsMixed);
        Assert.Equal("Rock & Lee", episodes[2].Title);
    }

    [Fact]
    public void KitsuAnswerBecomesAniListMedia()
    {
        var media = AnimeSources.FromKitsu(Json("""
            { "data": [ { "id": "1555", "attributes": { "canonicalTitle": "Naruto: Shippuuden", "startDate": "2007-02-15", "subtype": "TV" },
                          "relationships": { "mediaRelationships": { "data": [ { "type": "mediaRelationships", "id": "1" }, { "type": "mediaRelationships", "id": "2" } ] } } } ],
              "included": [ { "type": "mediaRelationships", "id": "1", "attributes": { "role": "prequel" }, "relationships": { "destination": { "data": { "type": "anime", "id": "11" } } } },
                            { "type": "mediaRelationships", "id": "2", "attributes": { "role": "adaptation" }, "relationships": { "destination": { "data": { "type": "manga", "id": "35" } } } } ] }
            """), Map());

        var m = Assert.Single(media);
        Assert.Equal(1735, m.GetProperty("id").GetInt32());
        Assert.Equal(2007, m.GetProperty("startDate").GetProperty("year").GetInt32());
        var edge = Assert.Single(m.GetProperty("relations").GetProperty("edges").EnumerateArray());
        Assert.Equal("PREQUEL", edge.GetProperty("relationType").GetString());
        Assert.Equal(20, edge.GetProperty("node").GetProperty("id").GetInt32());
    }

    [Fact]
    public void JikanAnswerBecomesAniListMedia()
    {
        var m = AnimeSources.FromJikan(Json("""
            { "data": { "mal_id": 1735, "title": "Naruto: Shippuuden", "type": "TV", "aired": { "from": "2007-02-15T00:00:00+00:00" },
                        "relations": [ { "relation": "Prequel", "entry": [ { "mal_id": 20, "type": "anime" } ] },
                                       { "relation": "Adaptation", "entry": [ { "mal_id": 1, "type": "manga" } ] } ] } }
            """), Map());

        Assert.NotNull(m);
        Assert.Equal(15, m.Value.GetProperty("startDate").GetProperty("day").GetInt32());
        Assert.Equal(20, Assert.Single(m.Value.GetProperty("relations").GetProperty("edges").EnumerateArray()).GetProperty("node").GetProperty("id").GetInt32());
    }

    [Fact]
    public void OfflineDatabaseFollowsOnlySameTitleRelations()
    {
        using var file = new MemoryStream(Encoding.UTF8.GetBytes("""
            { "data": [
              { "sources": ["https://anilist.co/anime/1887"], "title": "Lucky☆Star", "type": "TV", "animeSeason": { "season": "SPRING", "year": 2007 }, "synonyms": [],
                "relatedAnime": ["https://anilist.co/anime/3080", "https://anilist.co/anime/849", "https://myanimelist.net/anime/3080"] },
              { "sources": ["https://anilist.co/anime/3080"], "title": "Lucky☆Star: Original na Visual to Animation", "type": "OVA", "animeSeason": { "year": 2008 }, "synonyms": [], "relatedAnime": [] },
              { "sources": ["https://anilist.co/anime/849"], "title": "Suzumiya Haruhi no Yuuutsu", "type": "TV", "animeSeason": { "year": 2006 }, "synonyms": [], "relatedAnime": [] },
              { "sources": ["https://myanimelist.net/anime/1"], "title": "no anilist", "relatedAnime": [] } ] }
            """));
        var offline = AnimeSources.ParseOffline(file);

        Assert.Equal(3, offline.Count);
        var m = Assert.Single(AnimeSources.FromOffline([1887], offline));
        Assert.Equal(4, m.GetProperty("startDate").GetProperty("month").GetInt32());
        var edge = Assert.Single(m.GetProperty("relations").GetProperty("edges").EnumerateArray()); // Haruhi (a cameo) is not followed
        Assert.Equal(3080, edge.GetProperty("node").GetProperty("id").GetInt32());
    }
}
