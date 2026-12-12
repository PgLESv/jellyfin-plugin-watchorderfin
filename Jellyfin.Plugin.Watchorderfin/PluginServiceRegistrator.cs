using Jellyfin.Plugin.Watchorderfin.Anime;
using Jellyfin.Plugin.Watchorderfin.Curated;
using Jellyfin.Plugin.Watchorderfin.Filler;
using Jellyfin.Plugin.Watchorderfin.Lists;
using Jellyfin.Plugin.Watchorderfin.Seerr;
using Jellyfin.Plugin.Watchorderfin.Tmdb;
using Jellyfin.Plugin.Watchorderfin.Wikidata;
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
        serviceCollection.AddSingleton<DiskCache>();
        serviceCollection.AddSingleton<TmdbClient>();
        serviceCollection.AddSingleton<AniListClient>();
        serviceCollection.AddSingleton<AnimeIdMap>();
        serviceCollection.AddSingleton<AnimeSources>();
        serviceCollection.AddSingleton<SeerrClient>();
        serviceCollection.AddSingleton<CuratedOrders>();
        serviceCollection.AddSingleton<ListImporter>();
        serviceCollection.AddSingleton<WikidataOrders>();
        serviceCollection.AddSingleton<FillerList>();
        serviceCollection.AddSingleton<WatchOrderService>();
        serviceCollection.AddHostedService<ScriptInjector>();
        serviceCollection.AddHostedService<Warmup>();
    }
}
