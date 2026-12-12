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
}
