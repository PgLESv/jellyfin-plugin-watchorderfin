using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Watchorderfin.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Watchorderfin.Curated;

/// <summary>
/// Watch orders written by hand in a JSON file (by default this plugin's own repository), for chronological and
/// crossover orders no API has. They use the same line format as manual orders.
/// </summary>
public sealed class CuratedOrders : IDisposable
{
    /// <summary>
    /// The default curated file: this plugin's repository.
    /// </summary>
    public const string DefaultUrl = "https://raw.githubusercontent.com/PgLESv/jellyfin-plugin-watchorderfin/main/curated/orders.json";

    private static readonly TimeSpan _maxAge = TimeSpan.FromHours(24);
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<CuratedOrders> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private (string Url, DateTime LoadedAt, IReadOnlyList<ManualOrder> Orders)? _cache;

    /// <summary>
    /// Initializes a new instance of the <see cref="CuratedOrders"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="logger">Logger.</param>
    public CuratedOrders(IHttpClientFactory httpClientFactory, ILogger<CuratedOrders> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>
    /// Gets the curated orders, downloading the file at most once a day; a stale copy on disk is used while offline.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The orders; empty when disabled or unavailable.</returns>
    public async Task<IReadOnlyList<ManualOrder>> GetAsync(CancellationToken cancellationToken)
    {
        var url = Plugin.Instance?.Configuration.CuratedUrl?.Trim();
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return [];
        }

        if (_cache is { } hit && hit.Url == url && DateTime.UtcNow - hit.LoadedAt < _maxAge)
        {
            return hit.Orders;
        }

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var file = Path.Combine(Plugin.Instance?.DataFolderPath ?? Path.GetTempPath(), "curated-orders.json");
            IReadOnlyList<ManualOrder> orders = [];
            try
            {
                var bytes = await _httpClientFactory.CreateClient().GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
                orders = Parse(bytes);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllBytesAsync(file, bytes, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Watchorderfin: could not download curated orders from {Url}", url);
                if (File.Exists(file))
                {
                    try
                    {
                        orders = Parse(await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false));
                    }
                    catch (JsonException)
                    {
                        // a broken copy is no worse than none
                    }
                }
            }

            _cache = (url, DateTime.UtcNow, orders);
            return orders;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _lock.Dispose();

    /// <summary>
    /// Parses the curated file: <c>[{ "id": "...", "name": "...", "entries": ["tmdb:movie:1726 | Iron Man", ...] }]</c>.
    /// </summary>
    /// <param name="json">File contents.</param>
    /// <returns>The orders, as manual orders.</returns>
    internal static IReadOnlyList<ManualOrder> Parse(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray()
            .Where(o => o.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                && o.TryGetProperty("entries", out var e) && e.ValueKind == JsonValueKind.Array)
            .Select(o => new ManualOrder
            {
                Id = o.GetProperty("id").GetString()!,
                Name = o.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : o.GetProperty("id").GetString()!,
                Entries = string.Join('\n', o.GetProperty("entries").EnumerateArray().Where(l => l.ValueKind == JsonValueKind.String).Select(l => l.GetString())),
            })
            .ToList();
    }
}
