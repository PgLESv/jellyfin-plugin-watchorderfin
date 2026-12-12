namespace Jellyfin.Plugin.Watchorderfin.Configuration;

/// <summary>
/// A watch order written by an admin. It shows on the page of every item it contains
/// (and on the series/seasons of the episodes it contains).
/// </summary>
public class ManualOrder
{
    /// <summary>
    /// Gets or sets the stable id.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the display name, e.g. "Cronológica".
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the entries, one per line (see ManualOrderParser).
    /// </summary>
    public string Entries { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a Jellyfin playlist id; when set, the playlist's items are the order and <see cref="Entries"/> is ignored.
    /// </summary>
    public string PlaylistId { get; set; } = string.Empty;
}
