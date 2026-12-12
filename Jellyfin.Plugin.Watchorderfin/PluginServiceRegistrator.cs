using Jellyfin.Plugin.Watchorderfin.Anime;
using Jellyfin.Plugin.Watchorderfin.Seerr;
using Jellyfin.Plugin.Watchorderfin.Tmdb;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Watchorderfin;

/// <summary>
/// Registers the plugin's services with Jellyfin's DI container.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<TmdbClient>();
        serviceCollection.AddSingleton<AniListClient>();
        serviceCollection.AddSingleton<AnimeIdMap>();
        serviceCollection.AddSingleton<SeerrClient>();
        serviceCollection.AddSingleton<WatchOrderService>();
        serviceCollection.AddHostedService<ScriptInjector>();
    }
}
