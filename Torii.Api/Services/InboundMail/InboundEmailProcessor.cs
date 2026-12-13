using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MimeKit;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Managers;
using Torii.Api.Models;

namespace Torii.Api.Services.InboundMail;

/// <summary>What processing an email led to (applied to its <see cref="InboundEmail"/> by the caller).</summary>
public sealed record InboundOutcome(
    InboundEmailStatus Status,
    string? Details,
    long? AuthorId = null,
    string? TicketNumber = null,
    long? TicketMessageId = null)
{
    public static InboundOutcome Rejected(string details, long? authorId = null) =>
        new(InboundEmailStatus.REJECTED, details, authorId);
}

/// <summary>
/// Turns an email into a ticket, or into a reply on the ticket it refers to. The sender must be
/// an active Torii user (looked up by email address); everything is done on their behalf through
/// <see cref="TicketManager"/>, so the usual rules apply (edges, visibility, notifications).
/// </summary>
public sealed class InboundEmailProcessor(
    ToriiDbContext db,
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
            .Select(u => new { u.Id, u.IsActive, u.Status })
            .FirstOrDefaultAsync(ct);
        if (user is null)
            return InboundOutcome.Rejected($"Unknown sender: no Torii account uses {address}.");
        if (!user.IsActive || user.Status != AccountStatus.ACTIVE)
            return InboundOutcome.Rejected($"The account of {address} is not active.", user.Id);

        var notes = new List<string>();
        try
        {
            var referenced = await FindReferencedTicketAsync(message, ct);
            if (referenced is not null)
            {
                var channelId = await FindReplyChannelAsync(referenced, user.Id, mailbox.TargetCustomerId, ct);
                if (channelId is not null)
                    return await AddReplyAsync(referenced, channelId.Value, message, user.Id, notes, ct);
                notes.Add($"Ticket {referenced} is not visible to the sender: a new ticket was created instead.");
            }

            return await CreateTicketAsync(mailbox, message, user.Id, notes, ct);
        }
        catch (ToriiException ex)
        {
            // Business rule refused by the ticket manager (edge, validation…).
            return InboundOutcome.Rejected(ex.Message, user.Id);
        }
    }

    /// <summary>Ticket tagged in the subject, or the ticket of an email this one answers.</summary>
    private async Task<string?> FindReferencedTicketAsync(MimeMessage message, CancellationToken ct)
    {
        if (MailContent.TicketTag(message.Subject) is { } tagged &&
            await db.Tickets.AnyAsync(t => t.Number == tagged, ct))
            return tagged;

        var ids = MailContent.ReferencedIds(message);
        if (ids.Count == 0)
            return null;
        return await db.InboundEmails
            .AsNoTracking()
            .Where(e => ids.Contains(e.MessageId) && e.TicketNumber != null)
            .OrderByDescending(e => e.Id)
            .Select(e => e.TicketNumber)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Channel of the ticket the sender takes part in (internal threads excluded), preferring
    /// the one with the mailbox's target customer.
    /// </summary>
    private Task<long?> FindReplyChannelAsync(string number, long userId, long targetCustomerId, CancellationToken ct)
        => db.TicketChannels
            .AsNoTracking()
            .Where(ch => ch.TicketNumber == number && !ch.IsDeleted && !ch.IsInternal &&
                         ch.Participants.Any(p => !p.Customer.IsDeleted && p.Customer.Members.Any(u => u.Id == userId)))
            .OrderByDescending(ch => ch.Participants.Any(p => p.CustomerId == targetCustomerId))
            .ThenBy(ch => ch.Id)
            .Select(ch => (long?)ch.Id)
            .FirstOrDefaultAsync(ct);

    private async Task<InboundOutcome> AddReplyAsync(
        string number, long channelId, MimeMessage message, long userId, List<string> notes, CancellationToken ct)
    {
        var posted = await tickets.PostMessageAsync(
            number, channelId, new PostMessageRequest(MailContent.ReplyHtml(message)), userId, ct);
        await AttachFilesAsync(number, channelId, message, userId, notes, ct);

        logger.LogInformation("Email from user {UserId} added as a reply to ticket {Number}.", userId, number);
        return new InboundOutcome(InboundEmailStatus.REPLY_ADDED, Join(notes), userId, number, posted.Id);
    }

    private async Task<InboundOutcome> CreateTicketAsync(
        InboundMailbox mailbox, MimeMessage message, long userId, List<string> notes, CancellationToken ct)
    {
        var sources = await edges.QuerySendable()
            .Where(e => e.TargetCustomerId == mailbox.TargetCustomerId && e.SourceCustomer.Members.Any(u => u.Id == userId))
            .Select(e => e.SourceCustomerId)
            .Distinct()
            .ToListAsync(ct);

        long sourceId;
        if (mailbox.DefaultSourceCustomerId is { } preferred && sources.Contains(preferred))
            sourceId = preferred;
        else if (sources.Count == 1)
            sourceId = sources[0];
        else
            return InboundOutcome.Rejected(sources.Count == 0
                ? "None of the sender's customers may send tickets to the mailbox's target customer."
                : "The sender belongs to several customers allowed to send to the target: set a default source customer on the mailbox.",
                userId);

        var created = await tickets.CreateAsync(new CreateTicketRequest(
            sourceId,
            mailbox.TargetCustomerId,
            MailContent.Title(message.Subject),
            MailContent.NewTicketHtml(message),
            mailbox.DefaultType,
            mailbox.DefaultPriority), userId, ct);

        var first = await db.TicketMessages
            .AsNoTracking()
            .Where(m => m.TicketChannel.TicketNumber == created.Number && !m.TicketChannel.IsInternal)
            .OrderBy(m => m.Id)
            .Select(m => new { m.Id, m.TicketChannelId })
            .FirstAsync(ct);
        await AttachFilesAsync(created.Number, first.TicketChannelId, message, userId, notes, ct);

        logger.LogInformation("Ticket {Number} created from an email of user {UserId}.", created.Number, userId);
        return new InboundOutcome(InboundEmailStatus.TICKET_CREATED, Join(notes), userId, created.Number, first.Id);
    }

    /// <summary>
    /// Uploads the attachments (attached emails as .eml) to the channel. Files over the size limit
    /// are skipped, and a failure only adds a note: the ticket / reply is already saved.
    /// </summary>
    private async Task AttachFilesAsync(
        string number, long channelId, MimeMessage message, long userId, List<string> notes, CancellationToken ct)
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
                await tickets.UploadFilesAsync(number, channelId, files, userId, ct);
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
