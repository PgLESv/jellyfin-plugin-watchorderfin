using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Watchorderfin;

/// <summary>
/// Text cache kept in memory and in the plugin's data folder, so answers from TMDB, AniList, Wikidata and
/// AnimeFillerList survive a server restart. Disk errors are logged and ignored: the cache never breaks a request.
/// </summary>
public sealed class DiskCache
{
    private readonly ConcurrentDictionary<string, (DateTime Expires, string Value)> _memory = new();
    private readonly Func<string> _directory;
    private readonly ILogger _logger;
    private int _cleaned;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskCache"/> class in the plugin's data folder.
    /// </summary>
    /// <param name="logger">Logger.</param>
    public DiskCache(ILogger<DiskCache> logger)
        : this(() => Path.Combine(Plugin.Instance?.DataFolderPath ?? Path.GetTempPath(), "cache"), logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskCache"/> class in a given folder.
    /// </summary>
    /// <param name="directory">Gets the cache folder.</param>
    /// <param name="logger">Logger.</param>
    internal DiskCache(Func<string> directory, ILogger logger)
    {
        _directory = directory;
        _logger = logger;
    }

    /// <summary>
    /// Gets a cached value.
    /// </summary>
    /// <param name="key">The key, e.g. a URL.</param>
    /// <returns>The value, or null when missing or expired.</returns>
    public string? Get(string key)
    {
        var now = DateTime.UtcNow;
        if (_memory.TryGetValue(key, out var hit))
        {
            return hit.Expires > now ? hit.Value : null;
        }

        CleanOnce();
        try
        {
            var file = FileFor(key);
            if (!File.Exists(file))
            {
                return null;
            }

            var text = File.ReadAllText(file);
            var newline = text.IndexOf('\n', StringComparison.Ordinal);
            if (newline < 0 || !long.TryParse(text.AsSpan(0, newline), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks))
            {
                return null;
            }

            var expires = new DateTime(ticks, DateTimeKind.Utc);
            var value = text[(newline + 1)..];
            _memory[key] = (expires, value);
            return expires > now ? value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Watchorderfin: could not read the cache");
            return null;
        }
    }

    /// <summary>
    /// Stores a value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <param name="ttl">How long it stays valid.</param>
    public void Set(string key, string value, TimeSpan ttl)
    {
        var expires = DateTime.UtcNow + ttl;
        _memory[key] = (expires, value);
        try
        {
            var file = FileFor(key);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);

            // write then rename, so a crash never leaves half a file behind
            var temp = file + ".tmp";
            File.WriteAllText(temp, expires.Ticks.ToString(CultureInfo.InvariantCulture) + "\n" + value);
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Watchorderfin: could not write the cache");
        }
    }

    private string FileFor(string key)
        => Path.Combine(_directory(), Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32] + ".txt");

    // expired files are removed once per server start
    private void CleanOnce()
    {
        if (System.Threading.Interlocked.Exchange(ref _cleaned, 1) == 1)
        {
            return;
        }

        try
        {
            var dir = _directory();
            if (!Directory.Exists(dir))
            {
                return;
            }

            var now = DateTime.UtcNow.Ticks;
            foreach (var file in Directory.EnumerateFiles(dir, "*.txt"))
            {
                using var reader = new StreamReader(file);
                if (long.TryParse(reader.ReadLine(), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && ticks > now)
                {
                    continue;
                }

                reader.Dispose();
                File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Watchorderfin: could not clean the cache");
        }
    }
}
