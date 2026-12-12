using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Jellyfin.Plugin.Watchorderfin.Anime;

/// <summary>
/// Builds AniList-shaped media JSON from other sources, so <see cref="AnimeOrders"/> works with any of them.
/// </summary>
internal static class AnimeMedia
{
    /// <summary>
    /// Creates one media object as AniList returns it.
    /// </summary>
    /// <param name="aniListId">AniList id.</param>
    /// <param name="format">AniList format (TV, MOVIE, OVA...).</param>
    /// <param name="title">Title.</param>
    /// <param name="year">Start year.</param>
    /// <param name="month">Start month.</param>
    /// <param name="day">Start day.</param>
    /// <param name="relations">Related AniList ids and AniList relation types.</param>
    /// <returns>The media JSON.</returns>
    public static JsonElement Create(int aniListId, string? format, string title, int? year, int? month, int? day, IEnumerable<(int Id, string Type)> relations)
        => JsonSerializer.SerializeToElement(new
        {
            id = aniListId,
            format,
            title = new { romaji = title, english = (string?)null },
            startDate = new { year, month, day },
            relations = new { edges = relations.Select(r => new { relationType = r.Type, node = new { id = r.Id, type = "ANIME" } }).ToList() },
        });

    /// <summary>
    /// Maps a source's format name to AniList's.
    /// </summary>
    /// <param name="format">TV, Movie, OVA, special...</param>
    /// <returns>The AniList format, or null.</returns>
    public static string? Format(string? format) => format?.ToUpperInvariant().Replace(' ', '_') switch
    {
        "TV" => "TV",
        "MOVIE" => "MOVIE",
        "OVA" => "OVA",
        "ONA" => "ONA",
        "SPECIAL" or "TV_SPECIAL" => "SPECIAL",
        "MUSIC" => "MUSIC",
        _ => null,
    };

    /// <summary>
    /// Parses yyyy-mm-dd (optionally followed by a time).
    /// </summary>
    /// <param name="date">The date text.</param>
    /// <returns>Year, month and day, each null when missing.</returns>
    public static (int? Year, int? Month, int? Day) Date(string? date)
    {
        var parts = (date ?? string.Empty).Split('T')[0].Split('-');
        return (Part(parts, 0), Part(parts, 1), Part(parts, 2));

        static int? Part(string[] parts, int i)
            => parts.Length > i && int.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
