using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Watchorderfin.Configuration;
using Jellyfin.Plugin.Watchorderfin.Lists;
using Jellyfin.Plugin.Watchorderfin.Manual;
using Jellyfin.Plugin.Watchorderfin.Seerr;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Watchorderfin.Api;

/// <summary>
/// Watch order endpoints used by the injected client script.
/// </summary>
[ApiController]
[Route("WatchOrder")]
public class WatchOrderController : ControllerBase
{
    // claim set by Jellyfin's auth handler (Jellyfin.Api InternalClaimTypes.UserId)
    private const string UserIdClaim = "Jellyfin-UserId";

    private readonly WatchOrderService _service;
    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly SeerrClient _seerr;
    private readonly ListImporter _lists;

    /// <summary>
    /// Initializes a new instance of the <see cref="WatchOrderController"/> class.
    /// </summary>
    /// <param name="service">Watch order service.</param>
    /// <param name="library">Library manager.</param>
    /// <param name="users">User manager.</param>
    /// <param name="seerr">Seerr client.</param>
    /// <param name="lists">Trakt/MDBList importer.</param>
    public WatchOrderController(WatchOrderService service, ILibraryManager library, IUserManager users, SeerrClient seerr, ListImporter lists)
    {
        _lists = lists;
        _seerr = seerr;
        _service = service;
        _library = library;
        _users = users;
    }

    /// <summary>
    /// Gets the watch orders for an item.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The orders.</returns>
    [HttpGet("{itemId}")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<WatchOrder>>> GetOrders([FromRoute] Guid itemId, CancellationToken cancellationToken)
    {
        var user = CurrentUser();
        var item = _library.GetItemById(itemId);
        if (user is null || item is null || !item.IsVisible(user))
        {
            return NotFound();
        }

        return Ok(await _service.GetOrdersAsync(item, user, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Resolves a manual order as typed in the config page, without saving it.
    /// </summary>
    /// <param name="order">The order.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One line per entry: its title, the library item id, and an error when it was not resolved.</returns>
    [HttpPost("Manual/Preview")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult> PreviewManual([FromBody] ManualOrder order, CancellationToken cancellationToken)
    {
        var user = CurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        var (built, lines) = await _service.PreviewManualAsync(order, user, cancellationToken).ConfigureAwait(false);
        // the editor needs each line's reference back to re-save it; Parse yields the same lines in the same order
        var parsed = ManualOrderParser.Parse(order.Entries);
        var result = new List<object>();
        for (var i = 0; i < parsed.Count; i++)
        {
            var entry = built.Entries[i];
            var candidates = await _service.CandidatesAsync(parsed[i], lines[i].Item is not null, user, cancellationToken).ConfigureAwait(false);
            result.Add(new { entry.Title, entry.JellyfinId, lines[i].Error, Ref = parsed[i].Text.Split('|')[0].Trim(), entry.Note, Source = parsed[i].Source, Candidates = candidates });
        }

        return Ok(result);
    }

    /// <summary>
    /// Searches TMDB and AniList for the manual order editor.
    /// </summary>
    /// <param name="query">Search text.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The hits.</returns>
    [HttpGet("Manual/Search")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult> SearchManual([FromQuery] string query, CancellationToken cancellationToken)
    {
        var user = CurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        return string.IsNullOrWhiteSpace(query)
            ? Ok(Array.Empty<ManualSearchResult>())
            : Ok(await _service.SearchExternalAsync(query.Trim(), user, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Lists the playlists the admin owns, to import one into a manual order.
    /// </summary>
    /// <returns>Id and name of each playlist.</returns>
    [HttpGet("Manual/Playlists")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult Playlists()
    {
        var user = CurrentUser();
        return user is null ? Unauthorized() : Ok(_service.GetOwnPlaylists(user).Select(p => new { p.Id, p.Name }));
    }

    /// <summary>
    /// Gets the line a manual order stores for each library item, with its title.
    /// </summary>
    /// <param name="itemIds">Library item ids.</param>
    /// <returns>Id, reference and title of each visible item, in the given order.</returns>
    [HttpPost("Manual/Refs")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult ManualRefs([FromBody] Guid[] itemIds)
    {
        var user = CurrentUser();
        if (user is null || itemIds is null)
        {
            return user is null ? Unauthorized() : BadRequest();
        }

        return Ok(itemIds
            .Select(id => (Id: id, Ref: _service.GetManualRef(id, user)))
            .Where(x => x.Ref is not null)
            .Select(x => new { Id = x.Id.ToString("N", System.Globalization.CultureInfo.InvariantCulture), x.Ref!.Value.Ref, x.Ref!.Value.Title }));
    }

    /// <summary>
    /// Requests a missing movie or season in Seerr as the current user.
    /// </summary>
    /// <param name="request">What to request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether it worked and a message to show.</returns>
    [HttpPost("Request")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> RequestMedia([FromBody] SeerrRequest request, CancellationToken cancellationToken)
    {
        var user = CurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        if (request is null || request.MediaType is not ("movie" or "tv") || request.TmdbId <= 0 || request.Season is < 1)
        {
            return BadRequest();
        }

        var (ok, message) = await _seerr.RequestAsync(request, user.Id, cancellationToken).ConfigureAwait(false);
        return Ok(new { Ok = ok, Message = message });
    }

    /// <summary>
    /// Gets Seerr's status for missing entries, in the order given.
    /// </summary>
    /// <param name="requests">The entries' requests (at most 50).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One status per request: 2 pending, 3 processing, 4 partially available, 5 available, or null.</returns>
    [HttpPost("Request/Status")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<int?>>> RequestStatus([FromBody] SeerrRequest[] requests, CancellationToken cancellationToken)
    {
        if (requests is null || requests.Length > 50 || requests.Any(r => r is null || r.MediaType is not ("movie" or "tv") || r.TmdbId <= 0))
        {
            return BadRequest();
        }

        // sequential on purpose: entries of one series share a cached Seerr answer
        var statuses = new List<int?>();
        foreach (var request in requests)
        {
            statuses.Add(await _seerr.GetStatusAsync(request, cancellationToken).ConfigureAwait(false));
        }

        return statuses;
    }

    /// <summary>
    /// Converts a Trakt or MDBList list into manual order lines.
    /// </summary>
    /// <param name="url">The list URL.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lines, or an error message.</returns>
    [HttpGet("Manual/ImportList")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult> ImportList([FromQuery] string url, CancellationToken cancellationToken)
    {
        var (lines, error) = await _lists.ImportAsync(url, cancellationToken).ConfigureAwait(false);
        return Ok(new { Lines = lines, Error = error });
    }

    private Jellyfin.Database.Implementations.Entities.User? CurrentUser()
    {
        var userId = User.Claims.FirstOrDefault(c => c.Type == UserIdClaim)?.Value;
        return Guid.TryParse(userId, out var id) ? _users.GetUserById(id) : null;
    }

    /// <summary>
    /// Serves the client script injected into jellyfin-web.
    /// </summary>
    /// <returns>The script.</returns>
    [HttpGet("client.js")]
    [AllowAnonymous]
    [Produces("application/javascript")]
    public ActionResult GetClientScript()
    {
        var stream = typeof(Plugin).Assembly.GetManifestResourceStream(typeof(Plugin).Namespace + ".Web.client.js");
        return stream is null ? NotFound() : File(stream, "application/javascript");
    }
}
