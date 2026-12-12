using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;

namespace Jellyfin.Plugin.Watchorderfin.Tmdb;

/// <summary>
/// Minimal TMDB v3 client with an in-memory cache.
/// </summary>
public class TmdbClient
{
    private static readonly TimeSpan _cacheTtl = TimeSpan.FromHours(24);

    // shortcut: unbounded in-memory cache, lost on restart; move to a disk cache when manual/curated orders land
    private readonly ConcurrentDictionary<string, (DateTime Expires, string Json)> _cache = new();
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IServerConfigurationManager _serverConfig;

    /// <summary>
    /// Initializes a new instance of the <see cref="TmdbClient"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="serverConfig">Server configuration, for the metadata language.</param>
    public TmdbClient(IHttpClientFactory httpClientFactory, IServerConfigurationManager serverConfig)
    {
        _httpClientFactory = httpClientFactory;
        _serverConfig = serverConfig;
    }

    /// <summary>
    /// GETs a TMDB v3 path, e.g. <c>movie/603</c>.
    /// </summary>
    /// <param name="path">Path relative to the API root.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The JSON root, or null when TMDB answers 404 or no key is configured.</returns>
    public async Task<JsonElement?> GetAsync(string path, CancellationToken cancellationToken)
    {
        var key = Plugin.Instance?.Configuration.TmdbApiKey?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        var cfg = _serverConfig.Configuration;
        var language = string.IsNullOrEmpty(cfg.MetadataCountryCode)
            ? cfg.PreferredMetadataLanguage
            : $"{cfg.PreferredMetadataLanguage}-{cfg.MetadataCountryCode}";
        var url = $"https://api.themoviedb.org/3/{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}language={Uri.EscapeDataString(language ?? "en")}";

        if (_cache.TryGetValue(url, out var hit) && hit.Expires > DateTime.UtcNow)
        {
            return Parse(hit.Json);
        }

        // a v4 read access token is a JWT (has dots); a v3 key is a plain hex string
        using var request = new HttpRequestMessage(HttpMethod.Get, key.Contains('.', StringComparison.Ordinal) ? url : $"{url}&api_key={key}");
        if (key.Contains('.', StringComparison.Ordinal))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        using var response = await _httpClientFactory.CreateClient().SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        _cache[url] = (DateTime.UtcNow + _cacheTtl, json);
        return Parse(json);
    }

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
