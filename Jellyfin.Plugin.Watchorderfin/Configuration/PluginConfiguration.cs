using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Watchorderfin.Configuration;

/// <summary>
/// Plugin configuration.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the TMDB API key (v3 key) or read access token (v4).
    /// </summary>
    public string TmdbApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Seerr (Jellyseerr/Overseerr) base URL, e.g. http://10.0.0.5:5055.
    /// </summary>
    public string SeerrUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Seerr API key. Kept on the server; clients only call the plugin's endpoint.
    /// </summary>
    public string SeerrApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Trakt API client id, to import Trakt lists.
    /// </summary>
    public string TraktClientId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the MDBList API key, to import MDBList lists.
    /// </summary>
    public string MdbListApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the URL of a curated orders JSON file; empty disables curated orders.
    /// </summary>
    public string CuratedUrl { get; set; } = Curated.CuratedOrders.DefaultUrl;

    /// <summary>
    /// Gets or sets a value indicating whether TMDB collections (movie franchises) are shown.
    /// </summary>
    public bool EnableTmdbCollections { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether TMDB episode groups (alternative episode orders) are shown.
    /// </summary>
    public bool EnableTmdbEpisodeGroups { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether anime release orders (AniList and its fallbacks) are shown.
    /// </summary>
    public bool EnableAniList { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether Wikidata series orders are shown.
    /// </summary>
    public bool EnableWikidata { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether no-filler orders scraped from AnimeFillerList are shown. Off by default:
    /// the site has no API, so this reads its HTML.
    /// </summary>
    public bool EnableFillerList { get; set; }

    /// <summary>
    /// Gets or sets the watch orders written by admins.
    /// </summary>
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "The config page posts JSON, which needs a setter.")]
    public Collection<ManualOrder> ManualOrders { get; set; } = [];
}
