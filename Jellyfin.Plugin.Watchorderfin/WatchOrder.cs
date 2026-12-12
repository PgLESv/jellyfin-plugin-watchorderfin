using System.Collections.Generic;

namespace Jellyfin.Plugin.Watchorderfin;

/// <summary>
/// One way to watch a franchise or series (release order, DVD order, ...).
/// </summary>
/// <param name="Id">Stable id of the order.</param>
/// <param name="Name">Display name.</param>
/// <param name="Source">Where the order came from.</param>
/// <param name="Entries">Entries in watch order.</param>
public sealed record WatchOrder(string Id, string Name, string Source, IReadOnlyList<WatchOrderEntry> Entries);
