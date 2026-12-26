using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Controllers;

[Authorize]
[RequireFeature(Feature.TICKETS)]
[Route("api/t/{tenant}/tickets")]
public class TicketController(TicketManager tickets) : ToriController
{
    /// <summary>Maximum size of one upload request (all files together).</summary>
    private const long MaxUploadRequestBytes = 100L * 1024 * 1024;

    /// <summary>
    /// One page of the tickets visible to the signed-in user in the tenant (through their parties), newest
    /// first. <c>search</c> matches the number, the title or the reference; <c>status</c> (repeatable, e.g.
    /// <c>?status=NEW&amp;status=IN_PROGRESS</c>) keeps tickets where at least one of the user's
    /// channels has one of them; <c>type</c> / <c>priority</c> (repeatable) keep tickets of one of
    /// them. An absent filter means "any". <c>pageSize</c> is capped at 100.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<PagedResult<TicketListItemDto>>> List(
        [FromQuery] string? search,
        [FromQuery(Name = "status")] TicketStatus[]? statuses,
        [FromQuery(Name = "type")] TicketType[]? types,
        [FromQuery(Name = "priority")] TicketPriority[]? priorities,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = TicketManager.DefaultPageSize,
        [FromQuery] TicketSortField sort = TicketSortField.CREATED_AT,
        [FromQuery] SortDirection dir = SortDirection.DESC,
        CancellationToken ct = default)
        => Ok(await tickets.ListVisibleAsync(
            new TicketListQuery(
                search, NullIfEmpty(statuses), NullIfEmpty(types), NullIfEmpty(priorities), page, pageSize, sort, dir),
            ct));

    /// <summary>Changes the type and priority of the ticket (participants only; 404 otherwise).</summary>
    [HttpPut("{number}/classification")]
    public async Task<ActionResult<TicketListItemDto>> UpdateClassification(
        string number, UpdateTicketClassificationRequest request, CancellationToken ct)
        => Ok(await tickets.UpdateClassificationAsync(number, request.Type!.Value, request.Priority!.Value, ct));

    private static T[]? NullIfEmpty<T>(T[]? values) => values is { Length: > 0 } ? values : null;

    /// <summary>
    /// Parties of the signed-in user in the tenant that may send tickets, each with its allowed
    /// targets (active ticket edges, possibly in other tenants).
    /// </summary>
    [HttpGet("send-options")]
    public async Task<ActionResult<IReadOnlyList<TicketSendOptionDto>>> SendOptions(CancellationToken ct)
        => Ok(await tickets.GetSendOptionsAsync(ct));

    /// <summary>
    /// Creates a ticket, its channel between the source and target parties and the
    /// first message (403 if the user is not in the source party or no edge allows it).
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<TicketListItemDto>> Create(CreateTicketRequest request, CancellationToken ct)
        => Ok(await tickets.CreateAsync(request, ct));

    /// <summary>
    /// Changes the status of one channel of the ticket (members of a party of that
    /// channel only; 404 otherwise). Returns the updated listed ticket.
    /// </summary>
    [HttpPut("{number}/channels/{channelId:long}/status")]
    public async Task<ActionResult<TicketListItemDto>> UpdateChannelStatus(
        string number, long channelId, UpdateChannelStatusRequest request, CancellationToken ct)
        => Ok(await tickets.UpdateChannelStatusAsync(number, channelId, request.Status!.Value, ct));

    /// <summary>
    /// Tenant number of the ticket with this global reference (case, dashes and the TK prefix do
    /// not matter); 404 when the ticket is not visible in this tenant.
    /// </summary>
    [HttpGet("by-reference/{reference}")]
    public async Task<ActionResult<TicketByReferenceDto>> ByReference(string reference, CancellationToken ct)
        => Ok(await tickets.FindByReferenceAsync(reference, ct));

    /// <summary>
    /// Ticket details as seen by the signed-in user: only their channels, with the messages
    /// (404 if they take part in no channel of the ticket).
    /// </summary>
    [HttpGet("{number}")]
    public async Task<ActionResult<TicketDetailDto>> Get(string number, CancellationToken ct)
        => Ok(await tickets.GetDetailAsync(number, ct));

    /// <summary>Replies in one channel of the ticket (participants only; 404 otherwise).</summary>
    [HttpPost("{number}/channels/{channelId:long}/messages")]
    public async Task<ActionResult<TicketMessageDto>> PostMessage(
        string number, long channelId, PostMessageRequest request, CancellationToken ct)
        => Ok(await tickets.PostMessageAsync(number, channelId, request, ct));

    /// <summary>
    /// Posts in the internal thread of one of the user's parties on the ticket (created by its
    /// first message); only that party's members see it. 404 when the party takes no part.
    /// </summary>
    [HttpPost("{number}/internal/{partyId:long}/messages")]
    public async Task<ActionResult<TicketMessageDto>> PostInternalMessage(
        string number, long partyId, PostMessageRequest request, CancellationToken ct)
        => Ok(await tickets.PostInternalMessageAsync(number, partyId, request, ct));

    /// <summary>
    /// Forwards a message to another channel of the ticket: an existing one
    /// (<c>targetChannelId</c>) or the channel between <c>sourcePartyId</c> and
    /// <c>targetPartyId</c>, created if needed (edge required).
    /// </summary>
    [HttpPost("{number}/channels/{channelId:long}/messages/{messageId:long}/forward")]
    public async Task<ActionResult<ForwardResultDto>> ForwardMessage(
        string number, long channelId, long messageId, ForwardMessageRequest request, CancellationToken ct)
        => Ok(await tickets.ForwardMessageAsync(number, channelId, messageId, request, ct));

    /// <summary>
    /// Uploads files to a channel (multipart field <c>files</c>, several allowed; each file is
    /// limited by <c>Storage:MaxFileSizeMb</c>). Recorded in the channel's activity feed.
    /// </summary>
    [HttpPost("{number}/channels/{channelId:long}/files")]
    [RequestSizeLimit(MaxUploadRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadRequestBytes)]
    public async Task<ActionResult<IReadOnlyList<FileRefDto>>> UploadFiles(
        string number, long channelId, [FromForm] List<IFormFile> files, CancellationToken ct)
        => Ok(await tickets.UploadFilesAsync(number, channelId, files, ct));

    /// <summary>
    /// Downloads a file of a channel (participants only). Always served as an attachment with
    /// <c>nosniff</c>, so uploaded HTML / scripts are never rendered by the browser.
    /// </summary>
    [HttpGet("{number}/channels/{channelId:long}/files/{fileId:long}")]
    public async Task<IActionResult> DownloadFile(string number, long channelId, long fileId, CancellationToken ct)
    {
        var file = await tickets.OpenFileAsync(number, channelId, fileId, ct);
        await AuditLog.WriteAsync(AuditAction.FILE_DOWNLOADED, nameof(StoredFile), fileId.ToString(), file.FileName,
            new { ticket = number, channelId }, ct: ct);
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(file.Content, "application/octet-stream", file.FileName);
    }

    /// <summary>
    /// Forwards a file to another channel of the ticket (only the file id is linked): an existing
    /// channel, or the channel between two parties, created if needed (edge required).
    /// </summary>
    [HttpPost("{number}/channels/{channelId:long}/files/{fileId:long}/forward")]
    public async Task<ActionResult<ForwardFileResultDto>> ForwardFile(
        string number, long channelId, long fileId, ForwardFileRequest request, CancellationToken ct)
        => Ok(await tickets.ForwardFileAsync(number, channelId, fileId, request, ct));

    /// <summary>
    /// Opens a new channel on the ticket towards another party allowed by the ticket
    /// edges, with a first message. Returns the updated ticket details.
    /// </summary>
    [HttpPost("{number}/channels")]
    public async Task<ActionResult<TicketDetailDto>> OpenChannel(
        string number, OpenChannelRequest request, CancellationToken ct)
        => Ok(await tickets.OpenChannelAsync(number, request, ct));
}
