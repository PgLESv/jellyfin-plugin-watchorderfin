using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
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

    /// <summary>
    /// Initializes a new instance of the <see cref="WatchOrderController"/> class.
    /// </summary>
    /// <param name="service">Watch order service.</param>
    /// <param name="library">Library manager.</param>
    /// <param name="users">User manager.</param>
    public WatchOrderController(WatchOrderService service, ILibraryManager library, IUserManager users)
    {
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
        var userId = User.Claims.FirstOrDefault(c => c.Type == UserIdClaim)?.Value;
        var user = Guid.TryParse(userId, out var id) ? _users.GetUserById(id) : null;
        var item = _library.GetItemById(itemId);
        if (user is null || item is null || !item.IsVisible(user))
        {
            return NotFound();
        }

        return Ok(await _service.GetOrdersAsync(item, user, cancellationToken).ConfigureAwait(false));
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
