using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Watchorderfin.Wikidata;

/// <summary>
/// Orders from Wikidata's "part of the series" (P179) statements and their series ordinals: franchises that mix
/// movies and series (e.g. the MCU), which TMDB collections cannot express.
/// </summary>
public partial class WikidataOrders
{
    private static readonly TimeSpan _cacheTtl = TimeSpan.FromDays(7);

    private readonly DiskCache _cache;
    private readonly IHttpClientFactory _httpClientFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="WikidataOrders"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="cache">Disk cache.</param>
    public WikidataOrders(IHttpClientFactory httpClientFactory, DiskCache cache)
    {
        _httpClientFactory = httpClientFactory;
        _cache = cache;
    }

    /// <summary>
    /// Gets one order per series the title is part of, in series order (else release date).
    /// </summary>
    /// <param name="mediaType">movie or tv.</param>
    /// <param name="tmdbId">TMDB id of the title.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The orders; empty when Wikidata knows no series with two or more TMDB titles.</returns>
    public async Task<IReadOnlyList<WatchOrder>> GetAsync(string mediaType, int tmdbId, CancellationToken cancellationToken)
    {
        var key = "wikidata:" + mediaType + ":" + tmdbId.ToString(CultureInfo.InvariantCulture);
        if (_cache.Get(key) is string hit)
        {
            using var doc = JsonDocument.Parse(hit);
            return Parse(doc.RootElement);
        }

        var property = mediaType == "tv" ? "P4983" : "P4947";
        var query = $$"""
            SELECT ?series ?seriesLabel ?x ?xLabel ?movie ?tv ?ord (MIN(?date) AS ?d) WHERE {
              ?start wdt:{{property}} "{{tmdbId.ToString(CultureInfo.InvariantCulture)}}" .
              ?start wdt:P179 ?series .
              ?x p:P179 ?st . ?st ps:P179 ?series .
              OPTIONAL { ?st pq:P1545 ?ord }
              OPTIONAL { ?x wdt:P4947 ?movie } OPTIONAL { ?x wdt:P4983 ?tv } OPTIONAL { ?x wdt:P577 ?date }
              SERVICE wikibase:label { bd:serviceParam wikibase:language "pt-br,pt,en,mul". }
            } GROUP BY ?series ?seriesLabel ?x ?xLabel ?movie ?tv ?ord LIMIT 500
            """;
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://query.wikidata.org/sparql?query=" + Uri.EscapeDataString(query));
        request.Headers.Add("Accept", "application/sparql-results+json");

        // Wikidata asks every client for a descriptive User-Agent
        request.Headers.Add("User-Agent", "Watchorderfin-Jellyfin-plugin/1.0");
        using var response = await _httpClientFactory.CreateClient().SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var answer = JsonDocument.Parse(json);
        var orders = Parse(answer.RootElement);
        _cache.Set(key, json, _cacheTtl);
        return orders;
    }

    /// <summary>
    /// Builds the orders from SPARQL results.
    /// </summary>
    /// <param name="results">The SPARQL JSON answer.</param>
    /// <returns>One order per series with at least two titles that have a TMDB id and a release date or ordinal.</returns>
    internal static IReadOnlyList<WatchOrder> Parse(JsonElement results)
        => results.GetProperty("results").GetProperty("bindings").EnumerateArray()
            .Select(b => (
                Series: Value(b, "series"),
                SeriesName: Value(b, "seriesLabel"),
                Movie: Int(Value(b, "movie")),
                Tv: Int(Value(b, "tv")),
                Title: Value(b, "xLabel"),
                Ordinal: decimal.TryParse(Value(b, "ord"), NumberStyles.Number, CultureInfo.InvariantCulture, out var o) ? o : (decimal?)null,
                Date: Value(b, "d")))

            // undated, unnumbered or future entries are announced titles that do not exist yet
            .Where(r => (r.Movie ?? r.Tv) is not null && (r.Ordinal is not null || !string.IsNullOrEmpty(r.Date))
                && string.CompareOrdinal(r.Date, DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) <= 0)
            .GroupBy(r => r.Series)
            .Select(g => g
                .OrderBy(r => r.Ordinal ?? decimal.MaxValue)
                .ThenBy(r => string.IsNullOrEmpty(r.Date) ? "9999" : r.Date, StringComparer.Ordinal)
                .DistinctBy(r => (r.Movie, r.Tv))
                .ToList())
            .Where(g => g.Count >= 2)
            .Select(g => new WatchOrder(
                "wikidata-" + g[0].Series[(g[0].Series.LastIndexOf('/') + 1)..],
                "Wikidata: " + g[0].SeriesName,
                "Wikidata",
                g.Select(r => new WatchOrderEntry
                {
                    Kind = r.Movie is not null ? "movie" : "series",
                    TmdbId = (r.Movie ?? r.Tv)!.Value,
                    Title = Title(r.Title, r.Date),
                }).ToList()))
            .ToList();

    private static string Title(string label, string date)
    {
        // no label in pt/en: Wikidata answers the bare item id; the library title replaces it when linked
        var name = QId().IsMatch(label) ? "(sem título no Wikidata)" : label;
        return date.Length >= 4 ? $"{name} ({date[..4]})" : name;
    }

    private static string Value(JsonElement binding, string name)
        => binding.TryGetProperty(name, out var v) ? v.GetProperty("value").GetString() ?? string.Empty : string.Empty;

    private static int? Int(string value)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : null;

    [GeneratedRegex(@"^Q\d+$")]
    private static partial Regex QId();
}
