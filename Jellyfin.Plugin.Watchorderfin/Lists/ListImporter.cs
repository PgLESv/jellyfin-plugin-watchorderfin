using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Watchorderfin.Lists;

/// <summary>
/// Turns a Trakt or MDBList list URL into manual order lines.
/// </summary>
public partial class ListImporter
{
    private readonly IHttpClientFactory _httpClientFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="ListImporter"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    public ListImporter(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    /// <summary>
    /// Downloads a list and converts it to lines (<c>tmdb:movie:N | Title</c>...).
    /// </summary>
    /// <param name="url">A trakt.tv or mdblist.com list URL.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lines, or an error message.</returns>
    public async Task<(IReadOnlyList<string> Lines, string? Error)> ImportAsync(string url, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        if (TraktUrl().Match(url ?? string.Empty) is { Success: true } trakt)
        {
            if (string.IsNullOrWhiteSpace(config?.TraktClientId))
            {
                return ([], "Configure o Client ID do Trakt.");
            }

            var path = trakt.Groups["user"].Success
                ? $"users/{trakt.Groups["user"].Value}/lists/{trakt.Groups["list"].Value}/items"
                : $"lists/{trakt.Groups["list"].Value}/items";
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.trakt.tv/" + path);
            request.Headers.Add("trakt-api-version", "2");
            request.Headers.Add("trakt-api-key", config.TraktClientId.Trim());
            return await ReadAsync(request, FromTrakt, cancellationToken).ConfigureAwait(false);
        }

        if (MdbListUrl().Match(url ?? string.Empty) is { Success: true } mdb)
        {
            if (string.IsNullOrWhiteSpace(config?.MdbListApiKey))
            {
                return ([], "Configure a chave da API do MDBList.");
            }

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"https://api.mdblist.com/lists/{mdb.Groups["user"].Value}/{mdb.Groups["list"].Value}/items?apikey={Uri.EscapeDataString(config.MdbListApiKey.Trim())}");
            return await ReadAsync(request, FromMdbList, cancellationToken).ConfigureAwait(false);
        }

        return ([], "Use um link de lista do trakt.tv ou do mdblist.com.");
    }

    /// <summary>
    /// Converts Trakt list items, sorted by rank.
    /// </summary>
    /// <param name="items">The /items answer.</param>
    /// <returns>The lines.</returns>
    internal static IReadOnlyList<string> FromTrakt(JsonElement items)
        => items.EnumerateArray()
            .OrderBy(i => Int(i, "rank") ?? int.MaxValue)
            .Select(i => (Str(i, "type"), i) switch
            {
                ("movie", var x) when Tmdb(x, "movie") is int id => $"tmdb:movie:{id} | {Title(x.GetProperty("movie"))}",
                ("show", var x) when Tmdb(x, "show") is int id => $"tmdb:tv:{id} | {Title(x.GetProperty("show"))}",
                ("season", var x) when Tmdb(x, "show") is int id && Int(x.GetProperty("season"), "number") is int s
                    => $"tmdb:tv:{id} S{s:00} | {Title(x.GetProperty("show"))} - Temporada {s}",
                ("episode", var x) when Tmdb(x, "show") is int id && x.GetProperty("episode") is var e && Int(e, "season") is int s && Int(e, "number") is int n
                    => $"tmdb:tv:{id} S{s:00}E{n:00} | {Title(x.GetProperty("show"))} S{s:00}E{n:00} - {Str(e, "title")}",
                _ => null,
            })
            .Where(l => l is not null)
            .Select(l => l!.TrimEnd(' ', '-'))
            .ToList();

    /// <summary>
    /// Converts MDBList items (movies and shows), sorted by rank.
    /// </summary>
    /// <param name="list">The /items answer: an array, or an object with movies and shows.</param>
    /// <returns>The lines.</returns>
    internal static IReadOnlyList<string> FromMdbList(JsonElement list)
    {
        var items = list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().ToList()
            : new[] { "movies", "shows" }.SelectMany(k => list.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : []).ToList();
        return items
            .OrderBy(i => Int(i, "rank") ?? int.MaxValue)
            .Select(i => (Type: Str(i, "mediatype") == "show" ? "tv" : "movie", Id: Int(i, "tmdb_id") ?? Int(i, "id"), Title: Str(i, "title"), Year: Int(i, "release_year")))
            .Where(i => i.Id > 0)
            .Select(i => string.Create(CultureInfo.InvariantCulture, $"tmdb:{i.Type}:{i.Id} | {i.Title}{(i.Year is int y ? $" ({y})" : string.Empty)}"))
            .ToList();
    }

    private static string Title(JsonElement media)
        => Int(media, "year") is int year ? string.Create(CultureInfo.InvariantCulture, $"{Str(media, "title")} ({year})") : Str(media, "title");

    private static int? Tmdb(JsonElement item, string media)
        => item.TryGetProperty(media, out var m) && m.TryGetProperty("ids", out var ids) ? Int(ids, "tmdb") : null;

    private static int? Int(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static string Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? string.Empty).Replace('|', '/') : string.Empty;

    [GeneratedRegex(@"^https?://(?:www\.)?trakt\.tv/(?:users/(?<user>[\w.\-]+)/)?lists/(?<list>[\w\-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex TraktUrl();

    [GeneratedRegex(@"^https?://(?:www\.)?mdblist\.com/lists/(?<user>[\w.\-]+)/(?<list>[\w\-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MdbListUrl();

    private async Task<(IReadOnlyList<string> Lines, string? Error)> ReadAsync(HttpRequestMessage request, Func<JsonElement, IReadOnlyList<string>> convert, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClientFactory.CreateClient().SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return ([], response.StatusCode switch
                {
                    HttpStatusCode.NotFound => "Lista não encontrada (ela é pública?).",
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "A chave foi recusada.",
                    _ => "O site respondeu " + (int)response.StatusCode + ".",
                });
            }

            var lines = convert(await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken).ConfigureAwait(false));
            return lines.Count == 0 ? ([], "A lista não tem filmes ou séries com id do TMDB.") : (lines, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException)
        {
            return ([], "Não foi possível ler a lista.");
        }
    }
}
