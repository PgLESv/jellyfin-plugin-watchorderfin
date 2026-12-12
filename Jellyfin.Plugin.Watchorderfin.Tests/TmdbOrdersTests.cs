using System.Linq;
using System.Text.Json;
using Jellyfin.Plugin.Watchorderfin.Tmdb;
using Xunit;

namespace Jellyfin.Plugin.Watchorderfin.Tests;

public class TmdbOrdersTests
{
    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;

    [Fact]
    public void Collection_SortsByReleaseDate_UndatedLast()
    {
        var order = TmdbOrders.FromCollection(Json("""
            { "id": 2344, "name": "Matrix", "parts": [
              { "id": 3, "title": "Future", "release_date": "" },
              { "id": 2, "title": "Reloaded", "release_date": "2003-05-15" },
              { "id": 1, "title": "The Matrix", "release_date": "1999-03-30" } ] }
            """));

        Assert.NotNull(order);
        Assert.Equal([1, 2, 3], order.Entries.Select(e => e.TmdbId));
        Assert.Equal("The Matrix (1999)", order.Entries[0].Title);
        Assert.Equal("Future", order.Entries[2].Title);
        Assert.Equal("tmdb-collection-2344", order.Id);
    }

    [Fact]
    public void Collection_WithOneMovie_IsNull()
        => Assert.Null(TmdbOrders.FromCollection(Json("""{ "id": 1, "parts": [ { "id": 1 } ] }""")));

    [Fact]
    public void EpisodeGroup_FollowsGroupAndEpisodeOrder()
    {
        var order = TmdbOrders.FromEpisodeGroup(Json("""
            { "id": "abc", "name": "Arcos", "type": 5, "groups": [
              { "name": "Arco 2", "order": 2, "episodes": [ { "season_number": 1, "episode_number": 9, "name": "C", "order": 0 } ] },
              { "name": "Arco 1", "order": 1, "episodes": [
                { "season_number": 2, "episode_number": 1, "name": "B", "order": 1 },
                { "season_number": 1, "episode_number": 1, "name": "A", "order": 0, "id": 9001 } ] } ] }
            """), 42);

        Assert.Equal("Arcos (Story arc)", order.Name);
        Assert.Equal(["S01E01 - A", "S02E01 - B", "S01E09 - C"], order.Entries.Select(e => e.Title));
        Assert.Equal(["Arco 1", "Arco 1", "Arco 2"], order.Entries.Select(e => e.Group));
        Assert.All(order.Entries, e => Assert.Equal(42, e.TmdbId));
        Assert.Equal([9001, null, null], order.Entries.Select(e => e.TmdbEpisodeId)); // fallback when numbering differs
    }

    [Fact]
    public void IndexHtml_GetsScriptOnce()
    {
        var once = ScriptInjector.TransformIndexHtml(new PatchRequestPayload { Contents = "<html><body></body></html>" });
        var twice = ScriptInjector.TransformIndexHtml(new PatchRequestPayload { Contents = once });

        Assert.Contains("WatchOrder/client.js", once, System.StringComparison.Ordinal);
        Assert.Equal(once, twice);
    }
}
