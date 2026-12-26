using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MimeKit;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Managers;
using Torii.Api.Models;
using Torii.Api.Services.Auditing;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Services.InboundMail;

/// <summary>What processing an email led to (applied to its <see cref="InboundEmail"/> by the caller).</summary>
public sealed record InboundOutcome(
    InboundEmailStatus Status,
    string? Details,
    long? AuthorId = null,
    long? TicketId = null,
    long? TicketMessageId = null)
{
    public static InboundOutcome Rejected(string details, long? authorId = null) =>
        new(InboundEmailStatus.REJECTED, details, authorId);
}

/// <summary>
/// Turns an email into a ticket, or into a reply on the ticket it refers to. The sender must be
/// an active Torii user (looked up by email address) who can reach the mailbox's tenant;
/// everything is done on their behalf, in that tenant, through <see cref="TicketManager"/>, so
/// the usual rules apply (edges, visibility, notifications).
/// </summary>
public sealed class InboundEmailProcessor(
    ToriiDbContext db,
    ITenantContext tenant,
    TenantContextResolver tenants,
    IAuditContext audit,
    TicketManager tickets,
    TicketEdgeManager edges,
    IOptions<FileStorageOptions> storageOptions,
    ILogger<InboundEmailProcessor> logger)
{
    public async Task<InboundOutcome> ProcessAsync(InboundMailbox mailbox, MimeMessage message, CancellationToken ct)
    {
        var sender = MailContent.Sender(message);
        if (sender is null || string.IsNullOrWhiteSpace(sender.Address))
            return InboundOutcome.Rejected("No From address.");

        if (MailContent.AutomaticReason(message) is { } automatic)
            return InboundOutcome.Rejected(automatic);

        if (sender.Address.Equals(mailbox.Username, StringComparison.OrdinalIgnoreCase))
            return InboundOutcome.Rejected("Sent by the mailbox itself (loop).");

        if (mailbox.RequireSenderAuthentication && !MailContent.IsSenderAuthenticated(message, out var authDetails))
            return InboundOutcome.Rejected($"Sender not authenticated: {authDetails}");

        var address = sender.Address.Trim().ToLowerInvariant();
        var user = await db.Users
            .AsNoTracking()
            .Where(u => u.Email == address && !u.IsDeleted)
            .Select(u => new { u.Id, u.DisplayName, u.IsActive, u.Status })
            .FirstOrDefaultAsync(ct);
        if (user is null)
            return InboundOutcome.Rejected($"Unknown sender: no Torii account uses {address}.");
        if (!user.IsActive || user.Status != AccountStatus.ACTIVE)
            return InboundOutcome.Rejected($"The account of {address} is not active.", user.Id);

        // From here on, the sender acts in the mailbox's tenant (their own parties, R37).
        using var acting = await tenants.ActAsAsync(mailbox.TenantId, user.Id, ct);
        if (acting is null)
            return InboundOutcome.Rejected($"{address} has no access to this organization.", user.Id);
        using var auditActor = audit.Use(AuditSource.INBOUND_EMAIL, user.Id, user.DisplayName, address);

        var notes = new List<string>();
        try
        {
            var referenced = await FindReferencedTicketAsync(mailbox.TenantId, message, ct);
            if (referenced is not null)
            {
                var channelId = await FindReplyChannelAsync(referenced.Value, mailbox.TargetPartyId, ct);
                if (channelId is not null)
                    return await AddReplyAsync(mailbox.TenantId, referenced.Value, channelId.Value, message, user.Id, notes, ct);
                notes.Add("The ticket this email refers to is not visible to the sender: a new ticket was created instead.");
            }

            return await CreateTicketAsync(mailbox, message, user.Id, notes, ct);
        }
        catch (ToriiException ex)
        {
            // Business rule refused by the ticket manager (edge, validation…).
            return InboundOutcome.Rejected(ex.Message, user.Id);
        }
    }

    /// <summary>
    /// Ticket tagged in the subject (the mailbox tenant's number, or the global reference), or the
    /// ticket of an email of this mailbox's tenant that this one answers.
    /// </summary>
    private async Task<long?> FindReferencedTicketAsync(long tenantId, MimeMessage message, CancellationToken ct)
    {
        if (MailContent.TicketTag(message.Subject) is { } tagged)
        {
            long? id = TicketReferences.TryNormalize(tagged, out var reference) && tagged.StartsWith("TK", StringComparison.Ordinal)
                ? await db.Tickets.Where(t => t.Reference == reference).Select(t => (long?)t.Id).FirstOrDefaultAsync(ct)
                : await db.TenantTickets.Where(tt => tt.TenantId == tenantId && tt.Number == tagged)
                    .Select(tt => (long?)tt.TicketId).FirstOrDefaultAsync(ct);
            if (id is not null)
                return id;
        }

        var ids = MailContent.ReferencedIds(message);
        if (ids.Count == 0)
            return null;
        // Inbound emails are tenant-filtered: only this tenant's history is searched.
        return await db.InboundEmails
            .AsNoTracking()
            .Where(e => ids.Contains(e.MessageId) && e.TicketId != null)
            .OrderByDescending(e => e.Id)
            .Select(e => e.TicketId)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Exchange channel of the ticket one of the sender's parties takes part in, preferring the
    /// one with the mailbox's target party.
    /// </summary>
    private Task<long?> FindReplyChannelAsync(long ticketId, long targetPartyId, CancellationToken ct)
    {
        var partyIds = tenant.PartyIds.ToList();
        return db.TicketChannels
            .AsNoTracking()
            .Where(ch => ch.TicketId == ticketId && !ch.IsDeleted && !ch.IsInternal &&
                         ch.Participants.Any(p => partyIds.Contains(p.PartyId)))
            .OrderByDescending(ch => ch.Participants.Any(p => p.PartyId == targetPartyId))
            .ThenBy(ch => ch.Id)
            .Select(ch => (long?)ch.Id)
            .FirstOrDefaultAsync(ct);
    }

    private async Task<InboundOutcome> AddReplyAsync(
        long tenantId, long ticketId, long channelId, MimeMessage message, long userId, List<string> notes, CancellationToken ct)
    {
        var number = await db.TenantTickets
            .Where(tt => tt.TenantId == tenantId && tt.TicketId == ticketId)
            .Select(tt => tt.Number)
            .FirstAsync(ct);
        var posted = await tickets.PostMessageAsync(number, channelId, new PostMessageRequest(MailContent.ReplyHtml(message)), ct);
        await AttachFilesAsync(number, channelId, message, notes, ct);

        logger.LogInformation("Email from user {UserId} added as a reply to ticket {Number}.", userId, number);
        return new InboundOutcome(InboundEmailStatus.REPLY_ADDED, Join(notes), userId, ticketId, posted.Id);
    }

    private async Task<InboundOutcome> CreateTicketAsync(
        InboundMailbox mailbox, MimeMessage message, long userId, List<string> notes, CancellationToken ct)
    {
        var partyIds = tenant.PartyIds.ToList();
        var sources = await edges.QuerySendable()
            .Where(e => e.TargetPartyId == mailbox.TargetPartyId && partyIds.Contains(e.SourcePartyId))
            .Select(e => e.SourcePartyId)
            .Distinct()
            .ToListAsync(ct);

        long sourceId;
        if (mailbox.DefaultSourcePartyId is { } preferred && sources.Contains(preferred))
            sourceId = preferred;
        else if (sources.Count == 1)
            sourceId = sources[0];
        else
            return InboundOutcome.Rejected(sources.Count == 0
                ? "None of the sender's parties may send tickets to the mailbox's target."
                : "The sender belongs to several parties allowed to send to the target: set a default source on the mailbox.",
                userId);

        var created = await tickets.CreateAsync(new CreateTicketRequest(
            sourceId,
            mailbox.TargetPartyId,
            MailContent.Title(message.Subject),
            MailContent.NewTicketHtml(message),
            mailbox.DefaultType,
            mailbox.DefaultPriority), ct);

        var ticketId = await db.TenantTickets
            .Where(tt => tt.TenantId == mailbox.TenantId && tt.Number == created.Number)
            .Select(tt => tt.TicketId)
            .FirstAsync(ct);
        var first = await db.TicketMessages
            .AsNoTracking()
            .Where(m => m.TicketChannel.TicketId == ticketId && !m.TicketChannel.IsInternal)
            .OrderBy(m => m.Id)
            .Select(m => new { m.Id, m.TicketChannelId })
            .FirstAsync(ct);
        await AttachFilesAsync(created.Number, first.TicketChannelId, message, notes, ct);

        logger.LogInformation("Ticket {Number} created from an email of user {UserId}.", created.Number, userId);
        return new InboundOutcome(InboundEmailStatus.TICKET_CREATED, Join(notes), userId, ticketId, first.Id);
    }

    /// <summary>
    /// Uploads the attachments (attached emails as .eml) to the channel. Files over the size limit
    /// are skipped, and a failure only adds a note: the ticket / reply is already saved.
    /// </summary>
    private async Task AttachFilesAsync(
        string number, long channelId, MimeMessage message, List<string> notes, CancellationToken ct)
    {
        var maxBytes = storageOptions.Value.MaxFileSizeBytes;
        var files = new List<IFormFile>();
        var streams = new List<MemoryStream>();
        try
        {
            foreach (var entity in message.Attachments)
            {
                var (content, fileName, contentType) = await ReadAttachmentAsync(entity, ct);
                streams.Add(content);
                if (content.Length == 0)
                    continue;
                if (content.Length > maxBytes)
                {
                    notes.Add($"Attachment skipped (over {storageOptions.Value.MaxFileSizeMb} MB): {fileName}.");
                    continue;
                }
                files.Add(new FormFile(content, 0, content.Length, "files", fileName)
                {
                    Headers = new HeaderDictionary(),
                    ContentType = contentType,
                });
            }

            if (files.Count > 0)
                await tickets.UploadFilesAsync(number, channelId, files, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Attachments of an email could not be added to ticket {Number}.", number);
            notes.Add($"Attachments could not be added: {ex.Message}");
        }
        finally
        {
            foreach (var stream in streams)
                await stream.DisposeAsync();
        }
    }

    private static async Task<(MemoryStream Content, string FileName, string ContentType)> ReadAttachmentAsync(
        MimeEntity entity, CancellationToken ct)
    {
        var content = new MemoryStream();
        if (entity is MessagePart part)
        {
            if (part.Message is not { } attached)
                return (content, "attachment.eml", "message/rfc822");
            await attached.WriteToAsync(content, ct);
            var name = MailContent.Title(attached.Subject);
            content.Position = 0;
            return (content, $"{name}.eml", "message/rfc822");
        }

        if (entity is not MimePart file)
            return (content, "attachment", "application/octet-stream");
        if (file.Content is not null)
            await file.Content.DecodeToAsync(content, ct);
        content.Position = 0;
        return (content, file.FileName ?? "attachment", file.ContentType.MimeType);
    }

    private static string? Join(List<string> notes) => notes.Count == 0 ? null : string.Join(" ", notes);
}
