using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Watchorderfin.Anime;

/// <summary>
/// Anime relations with fallbacks: AniList first, then Kitsu, Jikan (MyAnimeList) and finally the offline
/// anime-offline-database, so a rate limit or outage on one site still gives an order.
/// </summary>
public sealed class AnimeSources : IDisposable
{
    private const string OfflineUrl = "https://github.com/manami-project/anime-offline-database/releases/latest/download/anime-offline-database-minified.json";
    private static readonly TimeSpan _offlineMaxAge = TimeSpan.FromDays(7);

    private static readonly Dictionary<string, string> _kitsuRoles = new()
    {
        ["sequel"] = "SEQUEL",
        ["prequel"] = "PREQUEL",
        ["parent_story"] = "PARENT",
        ["side_story"] = "SIDE_STORY",
    };

    private readonly AniListClient _aniList;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<AnimeSources> _logger;
    private readonly SemaphoreSlim _jikanThrottle = new(1, 1);
    private readonly SemaphoreSlim _offlineLock = new(1, 1);
    private Dictionary<int, OfflineAnime>? _offline;
    private DateTime _offlineLoadedAt;

    /// <summary>
    /// Initializes a new instance of the <see cref="AnimeSources"/> class.
    /// </summary>
    /// <param name="aniList">AniList client.</param>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="logger">Logger.</param>
    public AnimeSources(AniListClient aniList, IHttpClientFactory httpClientFactory, ILogger<AnimeSources> logger)
    {
        _aniList = aniList;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>
    /// Gets AniList-shaped media for AniList ids from the first source that answers.
    /// </summary>
    /// <param name="ids">AniList ids.</param>
    /// <param name="lookup">Id mapping, to translate Kitsu/MAL ids.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The media found.</returns>
    internal async Task<IReadOnlyList<JsonElement>> GetMediaAsync(IReadOnlyCollection<int> ids, AnimeIdMap.Lookup lookup, CancellationToken cancellationToken)
    {
        var sources = new (string Name, Func<Task<IReadOnlyList<JsonElement>>> Fetch)[]
        {
            ("AniList", () => _aniList.GetMediaAsync(ids, cancellationToken)),
            ("Kitsu", () => KitsuAsync(ids, lookup, cancellationToken)),
            ("Jikan", () => JikanAsync(ids, lookup, cancellationToken)),
            ("anime-offline-database", () => OfflineAsync(ids, cancellationToken)),
        };
        foreach (var (name, fetch) in sources)
        {
            try
            {
                var media = await fetch().ConfigureAwait(false);
                if (media.Count > 0)
                {
                    return media;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException or IOException
                || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                _logger.LogWarning("Watchorderfin: {Source} failed for anime {Ids} ({Error}); trying the next source", name, string.Join(',', ids), ex.Message);
            }
        }

        return [];
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _jikanThrottle.Dispose();
        _offlineLock.Dispose();
    }

    /// <summary>
    /// Converts a Kitsu JSON:API answer (anime with included mediaRelationships).
    /// </summary>
    /// <param name="json">The answer.</param>
    /// <param name="lookup">Id mapping.</param>
    /// <returns>The media, keyed by AniList id.</returns>
    internal static IReadOnlyList<JsonElement> FromKitsu(JsonElement json, AnimeIdMap.Lookup lookup)
    {
        var relations = json.TryGetProperty("included", out var inc)
            ? inc.EnumerateArray()
                .Where(i => i.GetProperty("type").GetString() == "mediaRelationships")
                .ToDictionary(i => i.GetProperty("id").GetString()!)
            : [];
        var media = new List<JsonElement>();
        foreach (var anime in json.GetProperty("data").EnumerateArray())
        {
            if (lookup.ByKitsu(int.Parse(anime.GetProperty("id").GetString()!, CultureInfo.InvariantCulture)) is not { } ids)
            {
                continue;
            }

            var attributes = anime.GetProperty("attributes");
            var edges = anime.GetProperty("relationships").GetProperty("mediaRelationships").GetProperty("data").EnumerateArray()
                .Select(r => relations.GetValueOrDefault(r.GetProperty("id").GetString()!))
                .Where(r => r.ValueKind == JsonValueKind.Object)
                .Select(r => (Role: r.GetProperty("attributes").GetProperty("role").GetString() ?? string.Empty, Dest: r.GetProperty("relationships").GetProperty("destination").GetProperty("data")))
                .Where(r => _kitsuRoles.ContainsKey(r.Role) && r.Dest.GetProperty("type").GetString() == "anime")
                .Select(r => (Ids: lookup.ByKitsu(int.Parse(r.Dest.GetProperty("id").GetString()!, CultureInfo.InvariantCulture)), Type: _kitsuRoles[r.Role]))
                .Where(r => r.Ids is not null)
                .Select(r => (r.Ids!.AniList, r.Type));
            var (y, m, d) = AnimeMedia.Date(Str(attributes, "startDate"));
            media.Add(AnimeMedia.Create(ids.AniList, AnimeMedia.Format(Str(attributes, "subtype")), Str(attributes, "canonicalTitle") ?? string.Empty, y, m, d, edges));
        }

        return media;
    }

    /// <summary>
    /// Converts a Jikan /anime/{id}/full answer.
    /// </summary>
    /// <param name="json">The answer.</param>
    /// <param name="lookup">Id mapping.</param>
    /// <returns>The media, or null when the anime is not mapped to AniList.</returns>
    internal static JsonElement? FromJikan(JsonElement json, AnimeIdMap.Lookup lookup)
    {
        var data = json.GetProperty("data");
        if (lookup.ByMal(data.GetProperty("mal_id").GetInt32()) is not { } ids)
        {
            return null;
        }

        var edges = data.TryGetProperty("relations", out var rel) && rel.ValueKind == JsonValueKind.Array
            ? rel.EnumerateArray()
                .Select(r => (Type: (r.GetProperty("relation").GetString() ?? string.Empty).ToUpperInvariant().Replace(' ', '_'), Entries: r.GetProperty("entry")))
                .Select(r => (Type: r.Type == "PARENT_STORY" ? "PARENT" : r.Type, r.Entries))
                .Where(r => r.Type is "SEQUEL" or "PREQUEL" or "PARENT" or "SIDE_STORY")
                .SelectMany(r => r.Entries.EnumerateArray()
                    .Where(e => Str(e, "type") == "anime")
                    .Select(e => (Ids: lookup.ByMal(e.GetProperty("mal_id").GetInt32()), r.Type)))
                .Where(r => r.Ids is not null)
                .Select(r => (r.Ids!.AniList, r.Type))
                .ToList()
            : [];
        var (y, m, d) = AnimeMedia.Date(data.TryGetProperty("aired", out var aired) ? Str(aired, "from") : null);
        return AnimeMedia.Create(ids.AniList, AnimeMedia.Format(Str(data, "type")), Str(data, "title") ?? string.Empty, y, m, d, edges);
    }

    /// <summary>
    /// Parses the anime-offline-database: only anime with an AniList id are kept.
    /// </summary>
    /// <param name="json">The database file.</param>
    /// <returns>The anime by AniList id.</returns>
    internal static Dictionary<int, OfflineAnime> ParseOffline(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = new Dictionary<int, OfflineAnime>();
        foreach (var e in doc.RootElement.GetProperty("data").EnumerateArray())
        {
            if (AniListIds(e.GetProperty("sources")).FirstOrDefault() is not (> 0 and var id))
            {
                continue;
            }

            var season = e.TryGetProperty("animeSeason", out var s) ? s : default;
            result.TryAdd(id, new OfflineAnime(
                Str(e, "title") ?? string.Empty,
                e.TryGetProperty("synonyms", out var syn) ? syn.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToArray() : [],
                AnimeMedia.Format(Str(e, "type")),
                season.ValueKind == JsonValueKind.Object && season.TryGetProperty("year", out var y) && y.ValueKind == JsonValueKind.Number ? y.GetInt32() : null,
                (season.ValueKind == JsonValueKind.Object ? Str(season, "season") : null) switch { "WINTER" => 1, "SPRING" => 4, "SUMMER" => 7, "FALL" => 10, _ => null },
                AniListIds(e.GetProperty("relatedAnime")).ToArray()));
        }

        return result;
    }

    /// <summary>
    /// Converts offline entries, following only relations whose title shares the anime's first word: the offline
    /// database does not say what a relation is, and cameos (Lucky Star → Haruhi) would pull in other franchises.
    /// </summary>
    /// <param name="ids">AniList ids.</param>
    /// <param name="offline">The parsed database.</param>
    /// <returns>The media.</returns>
    internal static IReadOnlyList<JsonElement> FromOffline(IEnumerable<int> ids, IReadOnlyDictionary<int, OfflineAnime> offline)
        => ids
            .Where(offline.ContainsKey)
            .Select(id =>
            {
                var anime = offline[id];
                var key = FirstWord(anime.Title);
                var edges = anime.Related
                    .Where(r => r != id && offline.TryGetValue(r, out var other) && key.Length >= 3
                        && other.Names.Any(n => Letters(n).Contains(key, StringComparison.Ordinal)))
                    .Select(r => (r, (offline[r].Year ?? 0) < (anime.Year ?? 0) ? "PREQUEL" : "SEQUEL"));
                return AnimeMedia.Create(id, anime.Format, anime.Title, anime.Year, anime.Month, null, edges);
            })
            .ToList();

    private static IEnumerable<int> AniListIds(JsonElement urls)
        => urls.EnumerateArray()
            .Select(u => u.GetString() ?? string.Empty)
            .Where(u => u.StartsWith("https://anilist.co/anime/", StringComparison.Ordinal))
            .Select(u => int.TryParse(u["https://anilist.co/anime/".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(id => id > 0);

    private static string FirstWord(string title)
        => Letters(title.Split([' ', ':', '-', '☆', '!', '?'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty);

    private static string Letters(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private async Task<IReadOnlyList<JsonElement>> KitsuAsync(IReadOnlyCollection<int> ids, AnimeIdMap.Lookup lookup, CancellationToken cancellationToken)
    {
        var kitsuIds = ids.Select(id => lookup.ByAniList(id)?.Kitsu).OfType<int>().ToList();
        if (kitsuIds.Count == 0)
        {
            return [];
        }

        var media = new List<JsonElement>();
        foreach (var chunk in kitsuIds.Chunk(20))
        {
            var url = "https://kitsu.app/api/edge/anime?page%5Blimit%5D=20&include=mediaRelationships.destination"
                + "&fields%5Banime%5D=canonicalTitle,startDate,subtype,mediaRelationships&fields%5BmediaRelationships%5D=role,destination"
                + "&filter%5Bid%5D=" + string.Join(',', chunk.Select(i => i.ToString(CultureInfo.InvariantCulture)));
            var json = await _httpClientFactory.CreateClient().GetFromJsonAsync<JsonElement>(new Uri(url), cancellationToken).ConfigureAwait(false);
            media.AddRange(FromKitsu(json, lookup));
        }

        return media;
    }

    private async Task<IReadOnlyList<JsonElement>> JikanAsync(IReadOnlyCollection<int> ids, AnimeIdMap.Lookup lookup, CancellationToken cancellationToken)
    {
        var media = new List<JsonElement>();

        // shortcut: one request per anime at Jikan's 3/s limit; a big franchise takes ~20 s on the first view, then AniList usually answers again
        foreach (var mal in ids.Select(id => lookup.ByAniList(id)?.Mal).OfType<int>())
        {
            await _jikanThrottle.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var json = await _httpClientFactory.CreateClient().GetFromJsonAsync<JsonElement>(new Uri("https://api.jikan.moe/v4/anime/" + mal.ToString(CultureInfo.InvariantCulture) + "/full"), cancellationToken).ConfigureAwait(false);
                if (FromJikan(json, lookup) is JsonElement m)
                {
                    media.Add(m);
                }

                await Task.Delay(400, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _jikanThrottle.Release();
            }
        }

        return media;
    }

    private async Task<IReadOnlyList<JsonElement>> OfflineAsync(IReadOnlyCollection<int> ids, CancellationToken cancellationToken)
    {
        if (_offline is null || DateTime.UtcNow - _offlineLoadedAt > _offlineMaxAge)
        {
            await _offlineLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_offline is null || DateTime.UtcNow - _offlineLoadedAt > _offlineMaxAge)
                {
                    // only downloaded when AniList, Kitsu and Jikan all failed: ~60 MB, refreshed weekly
                    var file = Path.Combine(Plugin.Instance?.DataFolderPath ?? Path.GetTempPath(), "anime-offline-database.json");
                    if (!File.Exists(file) || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > _offlineMaxAge)
                    {
                        var bytes = await _httpClientFactory.CreateClient().GetByteArrayAsync(new Uri(OfflineUrl), cancellationToken).ConfigureAwait(false);
                        using (var check = new MemoryStream(bytes))
                        {
                            _offline = ParseOffline(check);
                        }

                        await File.WriteAllBytesAsync(file, bytes, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        using var stream = File.OpenRead(file);
                        _offline = ParseOffline(stream);
                    }

                    _offlineLoadedAt = DateTime.UtcNow;
                }
            }
            finally
            {
                _offlineLock.Release();
            }
        }

        return FromOffline(ids, _offline);
    }
}
