using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.Watchorderfin.Anime;

/// <summary>
/// One anime of the anime-offline-database.
/// </summary>
/// <param name="Title">Main title.</param>
/// <param name="Synonyms">Other titles.</param>
/// <param name="Format">AniList format.</param>
/// <param name="Year">Start year.</param>
/// <param name="Month">First month of the start season.</param>
/// <param name="Related">Related AniList ids, of any relation type.</param>
internal sealed record OfflineAnime(string Title, string[] Synonyms, string? Format, int? Year, int? Month, int[] Related)
{
    /// <summary>
    /// Gets every title of the anime.
    /// </summary>
    public IEnumerable<string> Names => Synonyms.Prepend(Title);
}
