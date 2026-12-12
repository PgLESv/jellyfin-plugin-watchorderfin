using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Watchorderfin.Anime;

/// <summary>
/// AniList / AniDB / TMDB id mapping from https://github.com/Fribb/anime-lists, cached on disk.
/// </summary>
public sealed class AnimeIdMap : IDisposable
{
    private const string Url = "https://raw.githubusercontent.com/Fribb/anime-lists/master/anime-list-full.json";
    private static readonly TimeSpan _maxAge = TimeSpan.FromDays(7);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<AnimeIdMap> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private Lookup? _lookup;
    private DateTime _loadedAt;

    /// <summary>
    /// Initializes a new instance of the <see cref="AnimeIdMap"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="logger">Logger.</param>
    public AnimeIdMap(IHttpClientFactory httpClientFactory, ILogger<AnimeIdMap> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>
    /// Gets the mapping, downloading it when missing or older than a week.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lookup, or null when it could not be loaded.</returns>
    internal async Task<Lookup?> GetAsync(CancellationToken cancellationToken)
    {
        if (_lookup is not null && DateTime.UtcNow - _loadedAt < _maxAge)
        {
            return _lookup;
        }

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_lookup is not null && DateTime.UtcNow - _loadedAt < _maxAge)
            {
                return _lookup;
            }

            var dir = Plugin.Instance?.DataFolderPath ?? Path.GetTempPath();
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "anime-list-full.json");
            if (!File.Exists(file) || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > _maxAge)
            {
                try
                {
                    var bytes = await _httpClientFactory.CreateClient().GetByteArrayAsync(new Uri(Url), cancellationToken).ConfigureAwait(false);
                    Parse(bytes); // only replace the file with something that parses
                    await File.WriteAllBytesAsync(file, bytes, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
                {
                    // keep using a stale copy rather than losing anime support while GitHub is unreachable
                    _logger.LogWarning(ex, "Watchorderfin: could not download the anime id mapping");
                }
            }

            if (File.Exists(file))
            {
                _lookup = Parse(await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false));
                _loadedAt = DateTime.UtcNow;
            }

            return _lookup;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _lock.Dispose();

    /// <summary>
    /// Parses anime-list-full.json.
    /// </summary>
    /// <param name="json">File contents.</param>
    /// <returns>The lookup.</returns>
    internal static Lookup Parse(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        var all = new List<AnimeIds>();
        var tvdbSeasons = new Dictionary<(int Tv, int Season), HashSet<int>>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (Int(e, "anilist_id") is not int aniList)
            {
                continue;
            }

            int? tv = null, movie = null, season = null;
            if (e.TryGetProperty("themoviedb_id", out var tmdb) && tmdb.ValueKind == JsonValueKind.Object)
            {
                tv = Int(tmdb, "tv");
                movie = Int(tmdb, "movie");
            }

            if (e.TryGetProperty("season", out var s) && s.ValueKind == JsonValueKind.Object)
            {
                season = Int(s, "tmdb");
                if (tv is int t && season is int sn && Int(s, "tvdb") is int tvdb)
                {
                    if (!tvdbSeasons.TryGetValue((t, sn), out var set))
                    {
                        tvdbSeasons[(t, sn)] = set = [];
                    }

                    set.Add(tvdb);
                }
            }

            all.Add(new AnimeIds(aniList, Int(e, "anidb_id"), tv, movie, season, Mal: Int(e, "mal_id"), Kitsu: Int(e, "kitsu_id")));
        }

        // several TVDB seasons mapped to one TMDB season usually means a stale TMDB season (e.g. every Oshi no Ko
        // season listed as TMDB season 1): keep it for matching, but flag it so nobody requests the wrong season
        return new Lookup(all.Select(a => a.TmdbTv is int t && a.TmdbSeason is int sn && tvdbSeasons.GetValueOrDefault((t, sn))?.Count > 1
            ? a with { TmdbSeasonUncertain = true }
            : a).ToList());
    }

    private static int? Int(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    /// <summary>
    /// Indexes over the mapping.
    /// </summary>
    internal sealed class Lookup
    {
        private readonly Dictionary<int, AnimeIds> _byAniList = new();
        private readonly Dictionary<int, AnimeIds> _byAniDb = new();
        private readonly Dictionary<int, AnimeIds> _byTmdbMovie = new();
        private readonly Dictionary<int, List<AnimeIds>> _byTmdbTv = new();
        private readonly Dictionary<int, AnimeIds> _byMal = new();
        private readonly Dictionary<int, AnimeIds> _byKitsu = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="Lookup"/> class.
        /// </summary>
        /// <param name="all">Every mapped anime.</param>
        public Lookup(IEnumerable<AnimeIds> all)
        {
            foreach (var a in all)
            {
                _byAniList.TryAdd(a.AniList, a);
                if (a.AniDb is int aniDb)
                {
                    _byAniDb.TryAdd(aniDb, a);
                }

                if (a.Mal is int mal)
                {
                    _byMal.TryAdd(mal, a);
                }

                if (a.Kitsu is int kitsu)
                {
                    _byKitsu.TryAdd(kitsu, a);
                }

                if (a.TmdbMovie is int movie)
                {
                    _byTmdbMovie.TryAdd(movie, a);
                }

                if (a.TmdbTv is int tv)
                {
                    if (!_byTmdbTv.TryGetValue(tv, out var list))
                    {
                        _byTmdbTv[tv] = list = [];
                    }

                    list.Add(a);
                }
            }
        }

        /// <summary>Finds by AniList id.</summary>
        /// <param name="id">AniList id.</param>
        /// <returns>The ids, or null.</returns>
        public AnimeIds? ByAniList(int id) => _byAniList.GetValueOrDefault(id);

        /// <summary>Finds by AniDB id.</summary>
        /// <param name="id">AniDB id.</param>
        /// <returns>The ids, or null.</returns>
        public AnimeIds? ByAniDb(int id) => _byAniDb.GetValueOrDefault(id);

        /// <summary>Finds by MyAnimeList id.</summary>
        /// <param name="id">MyAnimeList id.</param>
        /// <returns>The ids, or null.</returns>
        public AnimeIds? ByMal(int id) => _byMal.GetValueOrDefault(id);

        /// <summary>Finds by Kitsu id.</summary>
        /// <param name="id">Kitsu id.</param>
        /// <returns>The ids, or null.</returns>
        public AnimeIds? ByKitsu(int id) => _byKitsu.GetValueOrDefault(id);

        /// <summary>Finds by TMDB movie id.</summary>
        /// <param name="id">TMDB movie id.</param>
        /// <returns>The ids, or null.</returns>
        public AnimeIds? ByTmdbMovie(int id) => _byTmdbMovie.GetValueOrDefault(id);

        /// <summary>Finds the anime that make up a TMDB series, a season when given, else the earliest season.</summary>
        /// <param name="id">TMDB series id.</param>
        /// <param name="season">TMDB season number, or null.</param>
        /// <returns>The ids, or null.</returns>
        public AnimeIds? ByTmdbTv(int id, int? season)
        {
            if (!_byTmdbTv.TryGetValue(id, out var list))
            {
                return null;
            }

            return (season is null ? null : list.FirstOrDefault(a => a.TmdbSeason == season))
                ?? list.Where(a => a.TmdbSeason > 0).MinBy(a => a.TmdbSeason)
                ?? list[0];
        }
    }
}
