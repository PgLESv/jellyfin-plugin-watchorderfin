using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Watchorderfin.Manual;

/// <summary>
/// Parses the text of a manual order, one entry per line:
/// <code>
/// &lt;ref&gt; [S01[E02]] [| Title [| Note]]
/// ref: a Jellyfin details URL or jellyfin:&lt;id&gt;, tmdb:movie:N, tmdb:tv:N, anilist:N, anidb:N, imdb:ttN
/// </code>
/// A line with no recognized ref is a title to look up (source "title").
/// Empty lines and lines starting with # are ignored.
/// </summary>
internal static partial class ManualOrderParser
{
    /// <summary>
    /// Parses every line.
    /// </summary>
    /// <param name="text">The order text.</param>
    /// <returns>One item per non-comment line; invalid lines have a null <see cref="ManualLine.Source"/>.</returns>
    public static List<ManualLine> Parse(string? text)
    {
        var lines = new List<ManualLine>();
        foreach (var raw in (text ?? string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var parts = line.Split('|', 3, StringSplitOptions.TrimEntries);
            var spec = parts[0];
            var title = parts.Length > 1 ? parts[1] : null;
            var note = parts.Length > 2 ? parts[2] : null;

            int? season = null, episode = null;
            var se = SeasonEpisode().Match(spec);
            if (se.Success)
            {
                season = int.Parse(se.Groups[1].Value, CultureInfo.InvariantCulture);
                episode = se.Groups[2].Success ? int.Parse(se.Groups[2].Value, CultureInfo.InvariantCulture) : null;
                spec = spec[..se.Index].Trim();
            }

            var (source, id) = Ref(spec);
            if (source is null && spec.Length > 0 && !LooksLikeRef().IsMatch(spec))
            {
                // just a name, e.g. "Homem de Ferro (2008)": the editor looks it up and asks which one
                (source, id) = ("title", parts[0]);
                (season, episode) = (null, null);
            }

            lines.Add(new ManualLine(source, id, season, episode, string.IsNullOrEmpty(title) ? null : title, line, string.IsNullOrEmpty(note) ? null : note));
        }

        return lines;
    }

    private static (string? Source, string Id) Ref(string spec)
    {
        // a pasted details page URL: .../#/details?id=<32 hex>&serverId=...
        var url = JellyfinUrl().Match(spec);
        if (url.Success)
        {
            return ("jellyfin", url.Groups[1].Value.ToLowerInvariant());
        }

        var m = Prefixed().Match(spec);
        if (!m.Success)
        {
            return (null, spec);
        }

        var kind = m.Groups[1].Value.ToLowerInvariant();
        if (kind == "imdb")
        {
            return ImdbId().IsMatch(m.Groups[2].Value) ? ("imdb", m.Groups[2].Value.ToLowerInvariant()) : (null, spec);
        }

        var source = kind switch
        {
            "tmdb:movie" => "tmdb-movie",
            "tmdb:tv" => "tmdb-tv",
            _ => kind,
        };
        var id = m.Groups[2].Value.ToLowerInvariant();
        var valid = source == "jellyfin"
            ? Guid.TryParse(id, out _)
            : int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _);
        return valid ? (source, id) : (null, spec);
    }

    [GeneratedRegex(@"[?&]id=([0-9a-fA-F]{32})")]
    private static partial Regex JellyfinUrl();

    [GeneratedRegex(@"^(tmdb:movie|tmdb:tv|anilist|anidb|jellyfin|imdb):([0-9a-zA-Z-]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Prefixed();

    // a mistyped ref stays invalid instead of being searched as a title
    [GeneratedRegex(@"^(tmdb|anilist|anidb|jellyfin|imdb|https?):", RegexOptions.IgnoreCase)]
    private static partial Regex LooksLikeRef();

    [GeneratedRegex(@"^tt\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex ImdbId();

    [GeneratedRegex(@"\s+S(\d+)(?:E(\d+))?$", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonEpisode();
}
