namespace Jellyfin.Plugin.Watchorderfin.Manual;

/// <summary>
/// One parsed line of a manual order.
/// </summary>
/// <param name="Source">Id kind: jellyfin, tmdb-movie, tmdb-tv, anilist, anidb, imdb, or title (no id: the text is a title to
/// look up and confirm); null when the line is invalid.</param>
/// <param name="Id">The id (a Jellyfin item id in N format, or a number).</param>
/// <param name="Season">Season number, if given.</param>
/// <param name="Episode">Episode number, if given.</param>
/// <param name="Title">Title written by the admin, if any.</param>
/// <param name="Text">The original line, for previews and errors.</param>
/// <param name="Note">Note written by the admin, e.g. "opcional", if any.</param>
internal sealed record ManualLine(string? Source, string Id, int? Season, int? Episode, string? Title, string Text, string? Note = null);
