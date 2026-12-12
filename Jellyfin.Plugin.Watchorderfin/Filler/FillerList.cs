using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Watchorderfin.Filler;

/// <summary>
/// Canon/filler episode lists scraped from animefillerlist.com (it has no API).
/// </summary>
public partial class FillerList
{
    private const string Site = "https://www.animefillerlist.com";
    private static readonly TimeSpan _cacheTtl = TimeSpan.FromDays(7);

    // parsed pages in memory; the raw HTML also goes to the disk cache so restarts do not refetch the site
    private readonly ConcurrentDictionary<string, (DateTime Expires, object Value)> _cache = new();
    private readonly DiskCache _disk;
    private readonly IHttpClientFactory _httpClientFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="FillerList"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="disk">Disk cache.</param>
    public FillerList(IHttpClientFactory httpClientFactory, DiskCache disk)
    {
        _httpClientFactory = httpClientFactory;
        _disk = disk;
    }

    /// <summary>
    /// Finds the show matching one of the titles and returns its episode list.
    /// </summary>
    /// <param name="titles">Names the series is known by (name, original title...).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The show name and its episodes, or null when the site has no such show.</returns>
    public async Task<(string Show, IReadOnlyList<FillerEpisode> Episodes)?> FindAsync(IEnumerable<string?> titles, CancellationToken cancellationToken)
    {
        var index = await CachedAsync("index", async () => ParseIndex(await GetAsync("/shows", cancellationToken).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);
        // libraries often disambiguate remakes as "Black Clover (2017)"; the site does not
        var wanted = titles.Where(t => !string.IsNullOrWhiteSpace(t))
            .SelectMany(t => new[] { t!, TrailingYear().Replace(t!, string.Empty) })
            .Select(Normalize)
            .ToHashSet();
        var show = index.FirstOrDefault(s => s.Names.Any(wanted.Contains));
        if (show.Slug is null)
        {
            return null;
        }

        var episodes = await CachedAsync("show/" + show.Slug, async () => ParseShow(await GetAsync("/shows/" + show.Slug, cancellationToken).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);
        return episodes.Count == 0 ? null : (show.Display, episodes);
    }

    /// <summary>
    /// Parses the show index: each link's text is "English (Romaji)".
    /// </summary>
    /// <param name="html">The /shows page.</param>
    /// <returns>Slug, display name and the normalized names of each show.</returns>
    internal static IReadOnlyList<(string Slug, string Display, string[] Names)> ParseIndex(string html)
        => ShowLink().Matches(html)
            .Select(m => (Slug: m.Groups["slug"].Value, Display: WebUtility.HtmlDecode(m.Groups["name"].Value).Trim()))
            .Select(s => (s.Slug, s.Display, Names: TitleParts().Match(s.Display) is { Success: true } p
                ? new[] { Normalize(p.Groups[1].Value), Normalize(p.Groups[2].Value), Normalize(s.Display) }
                : new[] { Normalize(s.Display) }))
            .ToList();

    /// <summary>
    /// Parses a show page's episode table.
    /// </summary>
    /// <param name="html">The show page.</param>
    /// <returns>The episodes, in order.</returns>
    internal static IReadOnlyList<FillerEpisode> ParseShow(string html)
        => EpisodeRow().Matches(html)
            .Select(m => new FillerEpisode(
                int.Parse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture),
                WebUtility.HtmlDecode(m.Groups["title"].Value).Trim(),
                m.Groups["type"].Value))
            .ToList();

    /// <summary>
    /// Normalizes a title for matching: letters and digits only, and long vowels romanized either way ("Shippuuden" = "Shippuden").
    /// </summary>
    /// <param name="title">A title.</param>
    /// <returns>The normalized title.</returns>
    internal static string Normalize(string title)
    {
        var plain = new string(title.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        return LongVowel().Replace(plain, "$1");
    }

    private async Task<T> CachedAsync<T>(string key, Func<Task<T>> load, CancellationToken cancellationToken)
        where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_cache.TryGetValue(key, out var hit) && hit.Expires > DateTime.UtcNow)
        {
            return (T)hit.Value;
        }

        var value = await load().ConfigureAwait(false);
        _cache[key] = (DateTime.UtcNow + _cacheTtl, value);
        return value;
    }

    private async Task<string> GetAsync(string path, CancellationToken cancellationToken)
    {
        if (_disk.Get("filler:" + path) is string cached)
        {
            return cached;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, Site + path);
        request.Headers.Add("User-Agent", "Watchorderfin-Jellyfin-plugin/1.0");
        using var response = await _httpClientFactory.CreateClient().SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        _disk.Set("filler:" + path, html, _cacheTtl);
        return html;
    }

    [GeneratedRegex(@"<a href=""/shows/(?<slug>[^""/]+)"">(?<name>[^<]+)</a>")]
    private static partial Regex ShowLink();

    [GeneratedRegex(@"^(.*?)\s*\((.+)\)$")]
    private static partial Regex TitleParts();

    [GeneratedRegex(@"<tr class=""(?<type>[a-z_/]+) (?:odd|even)""[^>]*>\s*<td class=""Number"">(?<n>\d+)</td>\s*<td class=""Title"">\s*<a[^>]*>(?<title>[^<]*)</a>")]
    private static partial Regex EpisodeRow();

    [GeneratedRegex(@"\s*\(\d{4}\)\s*$")]
    private static partial Regex TrailingYear();

    [GeneratedRegex("([aeiou])\\1")]
    private static partial Regex LongVowel();
}
