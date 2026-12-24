using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Controllers.Tenants;

/// <summary>Inbound mailboxes of a tenant: emails read over IMAP become tickets (tenant admins).</summary>
[Authorize]
[RequireStaff]
[RequireTenantRole(TenantRole.TENANT_ADMIN)]
[RequireFeature(Feature.TICKETS)]
[Route("api/t/{tenant}/settings/inbound-mailboxes")]
public class TenantInboundMailboxController(InboundMailboxManager mailboxes) : ToriController
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<InboundMailboxDto>>> List(CancellationToken ct)
        => Ok(await mailboxes.ListAsync(ct));

    [HttpGet("{id:long}")]
    public async Task<ActionResult<InboundMailboxDto>> Get(long id, CancellationToken ct)
        => Ok(await mailboxes.GetDtoAsync(id, ct));

    [HttpPost]
    public async Task<ActionResult<InboundMailboxDto>> Create(InboundMailboxRequest request, CancellationToken ct)
        => Ok(await mailboxes.CreateAsync(request, CurrentUserId, ct));

    /// <summary>Saves the settings; an empty secret keeps the current one.</summary>
    [HttpPut("{id:long}")]
    public async Task<ActionResult<InboundMailboxDto>> Update(long id, InboundMailboxRequest request, CancellationToken ct)
        => Ok(await mailboxes.UpdateAsync(id, request, CurrentUserId, ct));

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await mailboxes.DeleteAsync(id, CurrentUserId, ct);
        return NoContent();
    }

    /// <summary>Signs in with the saved settings and opens the folders (502 with the server's error otherwise).</summary>
    [HttpPost("{id:long}/test")]
    public async Task<ActionResult<InboundMailboxTestResultDto>> Test(long id, CancellationToken ct)
        => Ok(await mailboxes.TestAsync(id, ct));

    /// <summary>Reads the unread emails now (409 while a poll is running).</summary>
    [HttpPost("{id:long}/poll")]
    public async Task<ActionResult<InboundPollResultDto>> Poll(long id, CancellationToken ct)
        => Ok(await mailboxes.PollNowAsync(id, ct));

    /// <summary>Emails read from the mailbox, newest first.</summary>
    [HttpGet("{id:long}/emails")]
    public async Task<ActionResult<PagedResult<InboundEmailDto>>> Emails(
        long id,
        [FromQuery] InboundEmailStatus? status,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = InboundMailboxManager.DefaultPageSize)
        => Ok(await mailboxes.ListEmailsAsync(id, status, page, pageSize, ct));

    /// <summary>Processes a rejected or failed email again (409 otherwise).</summary>
    [HttpPost("{id:long}/emails/{emailId:long}/retry")]
    public async Task<ActionResult<InboundEmailDto>> Retry(long id, long emailId, CancellationToken ct)
        => Ok(await mailboxes.RetryAsync(id, emailId, ct));

    /// <summary>Downloads the raw email (.eml), always as an attachment.</summary>
    [HttpGet("{id:long}/emails/{emailId:long}/raw")]
    public async Task<IActionResult> Raw(long id, long emailId, CancellationToken ct)
    {
        var file = await mailboxes.OpenRawAsync(id, emailId, ct);
        await AuditLog.WriteAsync(AuditAction.FILE_DOWNLOADED, nameof(InboundEmail), emailId.ToString(), file.FileName,
            new { mailboxId = id }, ct: ct);
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(file.Content, "application/octet-stream", file.FileName);
    }
}
