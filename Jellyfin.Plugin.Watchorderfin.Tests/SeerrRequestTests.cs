using System.Text.Json;
using Jellyfin.Plugin.Watchorderfin.Seerr;
using Xunit;

namespace Jellyfin.Plugin.Watchorderfin.Tests;

public class SeerrRequestTests
{
    [Fact]
    public void CreateSkipsUnknownIdsAndSpecials()
    {
        Assert.Null(SeerrRequest.Create("movie", null));
        Assert.Null(SeerrRequest.Create("movie", 0));
        Assert.Null(SeerrRequest.Create("tv", 1399, 0)); // Seerr cannot request specials

        var movie = SeerrRequest.Create("movie", 1726, 3);
        Assert.NotNull(movie);
        Assert.Null(movie.Season);

        var season = SeerrRequest.Create("tv", 1399, 2);
        Assert.NotNull(season);
        Assert.Equal(2, season.Season);
        Assert.Equal(1399, season.TmdbId);
    }

    [Fact]
    public void MediaStatusReadsMediaOrSeason()
    {
        var info = JsonDocument.Parse("""
            { "status": 4, "seasons": [ { "seasonNumber": 1, "status": 5 }, { "seasonNumber": 2, "status": 2 } ] }
            """).RootElement;

        Assert.Equal(4, SeerrClient.MediaStatus(info, null));
        Assert.Equal(5, SeerrClient.MediaStatus(info, 1));
        Assert.Equal(2, SeerrClient.MediaStatus(info, 2));
        Assert.Null(SeerrClient.MediaStatus(info, 3)); // season never requested
        Assert.Null(SeerrClient.MediaStatus(JsonDocument.Parse("""{ "status": 1 }""").RootElement, null)); // unknown
    }
}
