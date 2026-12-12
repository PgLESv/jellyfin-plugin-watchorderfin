using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Watchorderfin.Anime;
using Jellyfin.Plugin.Watchorderfin.Curated;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Watchorderfin;

/// <summary>
/// Loads the anime id mapping and the curated orders in the background at startup, so the first Watch Order after a
/// restart does not wait for them.
/// </summary>
public class Warmup : BackgroundService
{
    private readonly AnimeIdMap _animeIds;
    private readonly CuratedOrders _curated;
    private readonly ILogger<Warmup> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="Warmup"/> class.
    /// </summary>
    /// <param name="animeIds">Anime id mapping.</param>
    /// <param name="curated">Curated orders.</param>
    /// <param name="logger">Logger.</param>
    public Warmup(AnimeIdMap animeIds, CuratedOrders curated, ILogger<Warmup> logger)
    {
        _animeIds = animeIds;
        _curated = curated;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // let the server finish starting first
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);
            await Task.WhenAll(_animeIds.GetAsync(stoppingToken), _curated.GetAsync(stoppingToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // server stopping
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or System.IO.IOException or System.Text.Json.JsonException)
        {
            _logger.LogWarning(ex, "Watchorderfin: warmup failed; data will load on first use");
        }
    }
}
