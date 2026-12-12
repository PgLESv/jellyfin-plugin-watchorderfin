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
}
