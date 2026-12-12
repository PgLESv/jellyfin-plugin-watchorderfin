using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Watchorderfin.Seerr;

/// <summary>
/// Sends requests to Seerr (Jellyseerr/Overseerr API) on behalf of Jellyfin users. The API key never leaves the server.
/// </summary>
public class SeerrClient
{
    private static readonly TimeSpan _statusTtl = TimeSpan.FromMinutes(2);

    // shortcut: unbounded in-memory cache of Seerr media details; fine for one household's watch orders
    private readonly ConcurrentDictionary<string, (DateTime Expires, JsonElement? MediaInfo)> _status = new();
    private readonly IHttpClientFactory _httpClientFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="SeerrClient"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    public SeerrClient(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    /// <summary>
    /// Gets a value indicating whether a Seerr URL and API key are configured.
    /// </summary>
    public static bool Enabled => BaseUrl() is not null && !string.IsNullOrWhiteSpace(Plugin.Instance?.Configuration.SeerrApiKey);

    /// <summary>
    /// Requests a movie or season as the Seerr user linked to <paramref name="jellyfinUserId"/>, so Seerr's own
    /// permissions, quotas and auto-approval for that user apply.
    /// </summary>
    /// <param name="request">What to request.</param>
    /// <param name="jellyfinUserId">The Jellyfin user asking.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether it worked and a message for the user.</returns>
    public async Task<(bool Ok, string Message)> RequestAsync(SeerrRequest request, Guid jellyfinUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var baseUrl = BaseUrl();
        if (baseUrl is null || !Enabled)
        {
            return (false, "Seerr não está configurado.");
        }

        var client = _httpClientFactory.CreateClient();
        try
        {
            // shortcut: the user list is read on every request; cache it if requests get frequent
            using var users = await SendAsync(client, HttpMethod.Get, baseUrl + "api/v1/user?take=1000", null, cancellationToken).ConfigureAwait(false);
            if (!users.IsSuccessStatusCode)
            {
                return (false, "Seerr recusou a chave da API (" + (int)users.StatusCode + ").");
            }

            var wanted = jellyfinUserId.ToString("N", System.Globalization.CultureInfo.InvariantCulture);
            var list = await users.Content.ReadFromJsonAsync<JsonElement>(cancellationToken).ConfigureAwait(false);
            var seerrUser = list.GetProperty("results").EnumerateArray().FirstOrDefault(u =>
                u.TryGetProperty("jellyfinUserId", out var j) && j.ValueKind == JsonValueKind.String
                && Guid.TryParse(j.GetString(), out var g) && g == jellyfinUserId);
            if (seerrUser.ValueKind != JsonValueKind.Object)
            {
                // never fall back to the API key's own user: that would skip this user's quotas and approval rules
                return (false, "Seu usuário não está no Seerr. Entre no Seerr uma vez com a conta do Jellyfin.");
            }

            object seasons = request.Season is int s ? new[] { s } : "all";
            object body = request.MediaType == "tv"
                ? new { mediaType = "tv", mediaId = request.TmdbId, seasons, userId = seerrUser.GetProperty("id").GetInt32() }
                : new { mediaType = "movie", mediaId = request.TmdbId, userId = seerrUser.GetProperty("id").GetInt32() };
            using var response = await SendAsync(client, HttpMethod.Post, baseUrl + "api/v1/request", body, cancellationToken).ConfigureAwait(false);
            _status.TryRemove(baseUrl + "api/v1/" + request.MediaType + "/" + request.TmdbId.ToString(System.Globalization.CultureInfo.InvariantCulture), out _);
            return response.StatusCode switch
            {
                HttpStatusCode.Created => (true, "Solicitado"),
                HttpStatusCode.Accepted or HttpStatusCode.Conflict => (true, "Já solicitado"),
                HttpStatusCode.Forbidden => (false, await MessageAsync(response, "Sem permissão ou limite de pedidos atingido.", cancellationToken).ConfigureAwait(false)),
                _ => (false, await MessageAsync(response, "Seerr respondeu " + (int)response.StatusCode + ".", cancellationToken).ConfigureAwait(false)),
            };
        }
        catch (HttpRequestException)
        {
            return (false, "Não foi possível falar com o Seerr.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (false, "O Seerr não respondeu a tempo.");
        }
    }

    /// <summary>
    /// Gets what Seerr knows about a movie or season: pending, processing, available...
    /// </summary>
    /// <param name="request">The movie or season.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Seerr's media status (2 pending, 3 processing, 4 partially available, 5 available), or null when unknown or not requested.</returns>
    public async Task<int?> GetStatusAsync(SeerrRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var baseUrl = BaseUrl();
        if (baseUrl is null || !Enabled)
        {
            return null;
        }

        var url = baseUrl + "api/v1/" + (request.MediaType == "tv" ? "tv/" : "movie/") + request.TmdbId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!_status.TryGetValue(url, out var hit) || hit.Expires < DateTime.UtcNow)
        {
            JsonElement? info = null;
            try
            {
                using var response = await SendAsync(_httpClientFactory.CreateClient(), HttpMethod.Get, url, null, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken).ConfigureAwait(false);
                    info = json.TryGetProperty("mediaInfo", out var m) && m.ValueKind == JsonValueKind.Object ? m.Clone() : null;
                }
            }
            catch (HttpRequestException)
            {
                return null; // not cached: try again on the next view
            }

            hit = (DateTime.UtcNow + _statusTtl, info);
            _status[url] = hit;
        }

        return hit.MediaInfo is not JsonElement media ? null : MediaStatus(media, request.Season);
    }

    /// <summary>
    /// Reads a status from Seerr's mediaInfo: the media's own, or one season's.
    /// </summary>
    /// <param name="mediaInfo">The mediaInfo object of a Seerr movie or tv answer.</param>
    /// <param name="season">The season, or null for the whole media.</param>
    /// <returns>The status, or null when not requested.</returns>
    internal static int? MediaStatus(JsonElement mediaInfo, int? season)
    {
        int? status = mediaInfo.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : null;
        if (season is int number)
        {
            status = mediaInfo.TryGetProperty("seasons", out var seasons) && seasons.ValueKind == JsonValueKind.Array
                ? seasons.EnumerateArray()
                    .Where(x => x.TryGetProperty("seasonNumber", out var n) && n.ValueKind == JsonValueKind.Number && n.GetInt32() == number)
                    .Select(x => x.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.Number ? st.GetInt32() : (int?)null)
                    .FirstOrDefault()
                : null;
        }

        // 1 is Seerr's "unknown" (never requested); above 5 are blacklisted/deleted
        return status is >= 2 and <= 5 ? status : null;
    }

    private static string? BaseUrl()
    {
        var url = Plugin.Instance?.Configuration.SeerrUrl?.Trim();
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.ToString().TrimEnd('/') + "/"
            : null;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, object? body, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(method, url);
        message.Headers.Add("X-Api-Key", Plugin.Instance!.Configuration.SeerrApiKey.Trim());
        if (body is not null)
        {
            message.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> MessageAsync(HttpResponseMessage response, string fallback, CancellationToken cancellationToken)
    {
        try
        {
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken).ConfigureAwait(false);
            return json.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? fallback : fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }
}
