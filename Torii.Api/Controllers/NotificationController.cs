using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;

namespace Torii.Api.Controllers;

/// <summary>
/// In-app notifications of the signed-in user: on a tenant route, the tenant's notifications plus
/// the platform ones (R38); on the global route, the platform ones only (account requests).
/// </summary>
[Authorize]
[Route("api/notifications")]
[Route("api/t/{tenant}/notifications")]
public class NotificationController(NotificationManager notifications) : ToriController
{
    /// <summary>Latest notifications, newest first, with the unread total.</summary>
    [HttpGet]
    public async Task<ActionResult<NotificationListDto>> List(
        [FromQuery] bool unreadOnly = false, [FromQuery] int? take = null, CancellationToken ct = default)
        => Ok(await notifications.ListAsync(CurrentUserId, CurrentTenant.TenantId, unreadOnly, take, ct));

    /// <summary>Unread total + latest unread time (cheap, meant for polling).</summary>
    [HttpGet("unread")]
    public async Task<ActionResult<UnreadSummaryDto>> Unread(CancellationToken ct)
        => Ok(await notifications.GetUnreadSummaryAsync(CurrentUserId, CurrentTenant.TenantId, ct));

    [HttpPost("{id:long}/read")]
    public async Task<IActionResult> MarkRead(long id, CancellationToken ct)
    {
        await notifications.MarkReadAsync(CurrentUserId, id, ct);
        return NoContent();
    }

    /// <summary>Marks the notifications of a channel read (sent when the user views it).</summary>
    [HttpPost("channels/{channelId:long}/read")]
    public async Task<IActionResult> MarkChannelRead(long channelId, CancellationToken ct)
    {
        await notifications.MarkChannelReadAsync(CurrentUserId, channelId, ct);
        return NoContent();
    }

    /// <summary>Marks the notifications of a task read (sent when the user views it).</summary>
    [HttpPost("tasks/{taskCode}/read")]
    public async Task<IActionResult> MarkTaskRead(string taskCode, CancellationToken ct)
    {
        await notifications.MarkTaskReadAsync(CurrentUserId, taskCode, ct);
        return NoContent();
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        await notifications.MarkAllReadAsync(CurrentUserId, CurrentTenant.TenantId, ct);
        return NoContent();
    }
}
