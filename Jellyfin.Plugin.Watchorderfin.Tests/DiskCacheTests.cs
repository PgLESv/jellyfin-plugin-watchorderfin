using System;
using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Watchorderfin.Tests;

public sealed class DiskCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wof-cache-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Fact]
    public void ValuesSurviveANewInstanceUntilTheyExpire()
    {
        new DiskCache(() => _dir, NullLogger.Instance).Set("https://api/x?language=pt", "{\"a\":1}\nsecond line", TimeSpan.FromHours(1));
        new DiskCache(() => _dir, NullLogger.Instance).Set("old", "gone", TimeSpan.FromSeconds(-1));

        var restarted = new DiskCache(() => _dir, NullLogger.Instance);
        Assert.Equal("{\"a\":1}\nsecond line", restarted.Get("https://api/x?language=pt"));
        Assert.Null(restarted.Get("old"));
        Assert.Null(restarted.Get("missing"));
        Assert.Single(Directory.GetFiles(_dir)); // the expired file was cleaned up
    }
}
