using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Watchorderfin.Anime;

/// <summary>
/// Fetches anime and their relations from the AniList GraphQL API, cached per id.
/// </summary>
public class AniListClient
{
    private const string Query = """
        query ($ids: [Int]) {
          Page(perPage: 50) {
            media(id_in: $ids, type: ANIME) {
              id format episodes
              title { romaji english }
              startDate { year month day }
              relations { edges { relationType node { id type } } }
            }
          }
        }
        """;

    private static readonly TimeSpan _cacheTtl = TimeSpan.FromHours(24);

    // shortcut: unbounded in-memory cache, lost on restart; move to disk if AniList rate limits (90 req/min) start to bite
    private readonly ConcurrentDictionary<int, (DateTime Expires, JsonElement Media)> _cache = new();
    private readonly IHttpClientFactory _httpClientFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="AniListClient"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    public AniListClient(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    /// <summary>
    /// Gets the media with the given ids (at most 50 per call).
    /// </summary>
    /// <param name="ids">AniList ids.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The media found.</returns>
    public async Task<IReadOnlyList<JsonElement>> GetMediaAsync(IReadOnlyCollection<int> ids, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var result = new List<JsonElement>();
        var missing = new List<int>();
        foreach (var id in ids)
        {
            if (_cache.TryGetValue(id, out var hit) && hit.Expires > now)
            {
                result.Add(hit.Media);
            }
            else
            {
                missing.Add(id);
            }
        }

        foreach (var chunk in missing.Chunk(50))
        {
            using var response = await _httpClientFactory.CreateClient()
                .PostAsJsonAsync(new Uri("https://graphql.anilist.co"), new { query = Query, variables = new { ids = chunk } }, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
            foreach (var media in doc.RootElement.GetProperty("data").GetProperty("Page").GetProperty("media").EnumerateArray())
            {
                var clone = media.Clone();
                _cache[clone.GetProperty("id").GetInt32()] = (now + _cacheTtl, clone);
                result.Add(clone);
            }
        }

        return result;
    }
}
