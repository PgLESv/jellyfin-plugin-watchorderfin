using System;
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
