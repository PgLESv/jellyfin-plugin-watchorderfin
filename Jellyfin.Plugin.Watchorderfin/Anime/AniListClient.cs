using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Watchorderfin.Anime;

/// <summary>
/// Fetches anime and their relations from the AniList GraphQL API, cached per id.
/// </summary>
public sealed class AniListClient : IDisposable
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

    // relations rarely change; a long TTL keeps us far from the rate limit
    private static readonly TimeSpan _cacheTtl = TimeSpan.FromDays(7);

    // AniList allows ~30 requests/min (degraded mode) to 90; stay under the lower bound
    private static readonly TimeSpan _minInterval = TimeSpan.FromSeconds(2.1);

    // shortcut: unbounded in-memory cache, lost on restart; move to disk if restarts make us hit the rate limit
    private readonly DiskCache _cache;
    private readonly SemaphoreSlim _throttle = new(1, 1);
    private readonly IHttpClientFactory _httpClientFactory;
    private DateTime _nextRequest = DateTime.MinValue;

    /// <summary>
    /// Initializes a new instance of the <see cref="AniListClient"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="cache">Disk cache: survives restarts, so a restart does not hit the rate limit.</param>
    public AniListClient(IHttpClientFactory httpClientFactory, DiskCache cache)
    {
        _cache = cache;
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
            if (_cache.Get(CacheKey(id)) is string hit)
            {
                using var doc = JsonDocument.Parse(hit);
                result.Add(doc.RootElement.Clone());
            }
            else
            {
                missing.Add(id);
            }
        }

        foreach (var chunk in missing.Chunk(50))
        {
            using var response = await PostAsync(new { query = Query, variables = new { ids = chunk } }, cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
            foreach (var media in doc.RootElement.GetProperty("data").GetProperty("Page").GetProperty("media").EnumerateArray())
            {
                var clone = media.Clone();
                _cache.Set(CacheKey(clone.GetProperty("id").GetInt32()), clone.GetRawText(), _cacheTtl);
                result.Add(clone);
            }
        }

        return result;
    }

    private static string CacheKey(int id) => "anilist:" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Searches anime by title.
    /// </summary>
    /// <param name="query">Search text.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Up to 8 matches.</returns>
    public async Task<IReadOnlyList<JsonElement>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        const string Search = """
            query ($q: String) {
              Page(perPage: 8) {
                media(search: $q, type: ANIME) { id format title { romaji english } startDate { year } coverImage { medium } }
              }
            }
            """;
        using var response = await PostAsync(new { query = Search, variables = new { q = query } }, cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
        return doc.RootElement.GetProperty("data").GetProperty("Page").GetProperty("media").EnumerateArray().Select(m => m.Clone()).ToList();
    }

    /// <inheritdoc />
    public void Dispose() => _throttle.Dispose();

    /// <summary>
    /// Sends one query, spacing requests and backing off after a 429 instead of extending the ban.
    /// </summary>
    private async Task<HttpResponseMessage> PostAsync(object body, CancellationToken cancellationToken)
    {
        await _throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var wait = _nextRequest - DateTime.UtcNow;
            if (wait > _minInterval)
            {
                // still inside a Retry-After window: fail fast, the TMDB orders are still served
                throw new HttpRequestException($"AniList rate limited for {wait.TotalSeconds:0}s more");
            }

            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }

            var response = await _httpClientFactory.CreateClient()
                .PostAsJsonAsync(new Uri("https://graphql.anilist.co"), body, cancellationToken)
                .ConfigureAwait(false);
            _nextRequest = DateTime.UtcNow + _minInterval;
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                _nextRequest = DateTime.UtcNow + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
            }

            if (!response.IsSuccessStatusCode)
            {
                using (response)
                {
                    response.EnsureSuccessStatusCode();
                }
            }

            return response;
        }
        finally
        {
            _throttle.Release();
        }
    }
}
