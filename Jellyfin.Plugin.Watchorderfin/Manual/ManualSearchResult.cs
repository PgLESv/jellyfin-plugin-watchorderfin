namespace Jellyfin.Plugin.Watchorderfin.Manual;

/// <summary>
/// An external search hit offered by the manual order editor.
/// </summary>
/// <param name="Ref">The line to store, e.g. tmdb:movie:603.</param>
/// <param name="Title">Display title with year.</param>
/// <param name="Detail">Source and type, e.g. "TMDB · Filme".</param>
/// <param name="Image">Poster URL, if any.</param>
/// <param name="JellyfinId">The library item, when the hit is already in the library.</param>
public sealed record ManualSearchResult(string Ref, string Title, string Detail, string? Image, string? JellyfinId);
