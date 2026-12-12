using System.Linq;
using Jellyfin.Plugin.Watchorderfin.Manual;
using Xunit;

namespace Jellyfin.Plugin.Watchorderfin.Tests;

public class ManualOrderParserTests
{
    [Fact]
    public void ParsesEveryKindOfLine()
    {
        var lines = ManualOrderParser.Parse("""
            # Monogatari, ordem cronológica
            tmdb:movie:1771 | Capitão América
            tmdb:tv:84958 S01E03
            TMDB:TV:84958 s02

            anilist:16498
            anidb:4563 | Kizumonogatari
            http://10.0.10.11:8096/web/#/details?id=591DFCD61059B3392670ECB0FD87F57D&serverId=abc
            jellyfin:591dfcd61059b3392670ecb0fd87f57d
            Homem de Ferro (2008)
            Star Wars: Uma Nova Esperança | | opcional
            imdb:tt0371746 | Homem de Ferro | recap
            imdb:12345
            tmdb:movie:abc
            """);

        Assert.Equal(12, lines.Count);
        Assert.Equal(("tmdb-movie", "1771", "Capitão América"), (lines[0].Source, lines[0].Id, lines[0].Title));
        Assert.Equal(("tmdb-tv", 1, 3), (lines[1].Source, lines[1].Season, lines[1].Episode));
        Assert.Equal(("tmdb-tv", 2, (int?)null), (lines[2].Source, lines[2].Season, lines[2].Episode));
        Assert.Equal(("anilist", "16498"), (lines[3].Source, lines[3].Id));
        Assert.Equal(("anidb", "Kizumonogatari"), (lines[4].Source, lines[4].Title));
        Assert.All(lines.Skip(5).Take(2), l => Assert.Equal(("jellyfin", "591dfcd61059b3392670ecb0fd87f57d"), (l.Source, l.Id)));
        Assert.Equal(("title", "Homem de Ferro (2008)"), (lines[7].Source, lines[7].Id)); // looked up, then confirmed
        Assert.Equal(("title", "Star Wars: Uma Nova Esperança", null, "opcional"), (lines[8].Source, lines[8].Id, lines[8].Title, lines[8].Note));
        Assert.Equal(("imdb", "tt0371746", "Homem de Ferro", "recap"), (lines[9].Source, lines[9].Id, lines[9].Title, lines[9].Note));
        Assert.Null(lines[10].Source); // not an IMDb id
        Assert.Null(lines[11].Source); // a mistyped ref is not searched as a title
        Assert.Null(lines[0].Note);
    }
}
