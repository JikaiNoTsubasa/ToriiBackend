using System.Collections.Concurrent;
using MailKit;
using MailKit.Search;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Models;

namespace Torii.Api.Services.InboundMail;

/// <summary>
/// One poll at a time per mailbox, shared by the background worker and the "poll now" /
/// retry actions of the administrators (single API instance assumed).
/// </summary>
public sealed class InboundMailboxLocks
{
    private readonly ConcurrentDictionary<long, SemaphoreSlim> _locks = new();

    public bool TryEnter(long mailboxId) => _locks.GetOrAdd(mailboxId, _ => new SemaphoreSlim(1, 1)).Wait(0);

    public void Release(long mailboxId)
    {
        if (_locks.TryGetValue(mailboxId, out var semaphore))
            semaphore.Release();
    }
}

/// <summary>
/// Reads the unread emails of a mailbox: each one is stored (raw .eml + <see cref="InboundEmail"/>
/// row, deduplicated by Message-ID), processed, then marked read (and moved to the processed
/// folder when one is set). A crash leaves the email unread so the next polls retry it, up to
/// <see cref="MaxAttempts"/> times.
/// </summary>
public sealed class InboundMailboxPoller(
    ToriiDbContext db,
    ImapConnector connector,
    InboundEmailProcessor processor,
    IFileStorage storage,
    ILogger<InboundMailboxPoller> logger)
{
    public const int MaxAttempts = 3;

    /// <summary>Emails read per poll; the rest waits for the next one.</summary>
    private const int BatchSize = 50;

    /// <summary>Larger emails are rejected without being downloaded.</summary>
    private const long MaxEmailBytes = 50L * 1024 * 1024;

    private sealed class Counts
    {
        public int Read, TicketsCreated, RepliesAdded, Rejected, Failed;

        public void Add(InboundEmailStatus status)
        {
            switch (status)
            {
                case InboundEmailStatus.TICKET_CREATED: TicketsCreated++; break;
                case InboundEmailStatus.REPLY_ADDED: RepliesAdded++; break;
                case InboundEmailStatus.REJECTED: Rejected++; break;
                case InboundEmailStatus.FAILED: Failed++; break;
            }
        }
    }

    /// <summary>Polls the mailbox and records the result (last poll, last error) on it.</summary>
    public async Task<InboundPollResultDto> PollAsync(long mailboxId, CancellationToken ct)
    {
        var mailbox = await db.InboundMailboxes.AsNoTracking().FirstAsync(m => m.Id == mailboxId, ct);
        var counts = new Counts();
        string? error = null;

        try
        {
            using var client = await connector.ConnectAsync(mailbox, ct);
            var folder = await client.GetFolderAsync(mailbox.Folder, ct);
            var processedFolder = mailbox.ProcessedFolder is null ? null : await client.GetFolderAsync(mailbox.ProcessedFolder, ct);
            await folder.OpenAsync(FolderAccess.ReadWrite, ct);

            var unread = await folder.SearchAsync(SearchQuery.NotSeen, ct);
            var summaries = unread.Count == 0
                ? []
                : await folder.FetchAsync(unread.Take(BatchSize).ToList(),
                    new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Size | MessageSummaryItems.Envelope), ct);

            foreach (var summary in summaries)
            {
                counts.Read++;
                var done = await HandleAsync(mailbox, folder, summary, counts, ct);
                if (!done)
                    continue;

                await folder.StoreAsync(summary.UniqueId, new StoreFlagsRequest(StoreAction.Add, MessageFlags.Seen) { Silent = true }, ct);
                if (processedFolder is not null)
                    await folder.MoveToAsync(summary.UniqueId, processedFolder, ct);
            }

            await client.DisconnectAsync(true, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Polling of mailbox {MailboxId} ({Name}) failed.", mailbox.Id, mailbox.Name);
            error = Truncate(ex.Message, 1000);
        }

        var now = DateTime.UtcNow;
        await db.InboundMailboxes
            .Where(m => m.Id == mailbox.Id)
            .ExecuteUpdateAsync(s =>
            {
                s.SetProperty(m => m.LastPolledAt, now);
                s.SetProperty(m => m.LastError, error);
                if (error is null)
                    s.SetProperty(m => m.LastSuccessAt, now);
            }, ct);

        if (counts.Read > 0)
            logger.LogInformation(
                "Mailbox {MailboxId}: {Read} email(s) read, {Created} ticket(s), {Replies} reply(ies), {Rejected} rejected, {Failed} failed.",
                mailbox.Id, counts.Read, counts.TicketsCreated, counts.RepliesAdded, counts.Rejected, counts.Failed);

        return new InboundPollResultDto(counts.Read, counts.TicketsCreated, counts.RepliesAdded, counts.Rejected, counts.Failed, error);
    }

    /// <summary>Handles one email; true when it is done with (to mark read), false to retry it later.</summary>
    private async Task<bool> HandleAsync(InboundMailbox mailbox, IMailFolder folder, IMessageSummary summary, Counts counts, CancellationToken ct)
    {
        var messageId = NormalizeId(summary.Envelope?.MessageId)
                        ?? $"imap-{folder.UidValidity}-{summary.UniqueId.Id}@mailbox-{mailbox.Id}.torii";

        var email = await db.InboundEmails.FirstOrDefaultAsync(e => e.MailboxId == mailbox.Id && e.MessageId == messageId, ct);
        if (email is not null && (email.Status != InboundEmailStatus.FAILED || email.Attempts >= MaxAttempts))
            return true; // already handled (e.g. marked unread again by someone)

        if (email is null && summary.Size > MaxEmailBytes)
        {
            db.InboundEmails.Add(NewRecord(mailbox, messageId, summary.Envelope, InboundEmailStatus.REJECTED,
                $"Email too large ({summary.Size / 1024 / 1024} MB, {MaxEmailBytes / 1024 / 1024} MB max)."));
            await db.SaveChangesAsync(ct);
            counts.Rejected++;
            return true;
        }

        MimeMessage message;
        if (email?.RawStorageKey is { } storedKey)
        {
            await using var raw = storage.OpenRead(storedKey);
            message = await MimeMessage.LoadAsync(raw, ct);
        }
        else
        {
            message = await folder.GetMessageAsync(summary.UniqueId, ct);
            email ??= NewRecord(mailbox, messageId, summary.Envelope, InboundEmailStatus.RECEIVED, null);
            if (email.Id == 0)
                db.InboundEmails.Add(email);
            await StoreRawAsync(email, message, ct);
        }

        var status = await ProcessAsync(mailbox, email, message, ct);
        counts.Add(status);
        return status != InboundEmailStatus.FAILED || email.Attempts >= MaxAttempts;
    }

    /// <summary>
    /// Processes a stored email and saves the outcome on its record; an unexpected error is
    /// recorded as FAILED (whatever the processing left in the change tracker is dropped).
    /// </summary>
    public async Task<InboundEmailStatus> ProcessAsync(InboundMailbox mailbox, InboundEmail email, MimeMessage message, CancellationToken ct)
    {
        email.Attempts++;
        await db.SaveChangesAsync(ct);
        var emailId = email.Id;

        InboundOutcome outcome;
        try
        {
            outcome = await processor.ProcessAsync(mailbox, message, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Inbound email {EmailId} of mailbox {MailboxId} could not be processed.", emailId, mailbox.Id);
            outcome = new InboundOutcome(InboundEmailStatus.FAILED, $"Processing error: {ex.Message}");
        }

        db.ChangeTracker.Clear();
        var now = DateTime.UtcNow;
        var details = outcome.Details is null ? null : Truncate(outcome.Details, 2000);
        await db.InboundEmails
            .Where(e => e.Id == emailId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, outcome.Status)
                .SetProperty(e => e.Details, details)
                .SetProperty(e => e.ProcessedAt, now)
                .SetProperty(e => e.AuthorId, outcome.AuthorId)
                .SetProperty(e => e.TicketId, outcome.TicketId)
                .SetProperty(e => e.TicketMessageId, outcome.TicketMessageId), ct);

        email.Status = outcome.Status;
        email.Details = details;
        email.ProcessedAt = now;
        email.AuthorId = outcome.AuthorId;
        email.TicketId = outcome.TicketId;
        email.TicketMessageId = outcome.TicketMessageId;
        return outcome.Status;
    }

    /// <summary>Keeps the raw email in the file storage, for inspection and retries.</summary>
    private async Task StoreRawAsync(InboundEmail email, MimeMessage message, CancellationToken ct)
    {
        using var raw = new MemoryStream();
        await message.WriteToAsync(raw, ct);
        raw.Position = 0;
        email.RawStorageKey = await storage.SaveAsync(email.TenantId, raw, ct);
        email.RawSize = raw.Length;
        email.Subject = Truncate(message.Subject ?? "", 1000);
        email.SentAt = message.Date == DateTimeOffset.MinValue ? null : message.Date.UtcDateTime;
        if (MailContent.Sender(message) is { } sender)
        {
            email.FromAddress = Truncate(sender.Address, 256);
            email.FromName = string.IsNullOrWhiteSpace(sender.Name) ? null : Truncate(sender.Name, 256);
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            storage.Delete(email.RawStorageKey);
            throw;
        }
    }

    private static InboundEmail NewRecord(InboundMailbox mailbox, string messageId, Envelope? envelope, InboundEmailStatus status, string? details)
    {
        var from = envelope?.From.Mailboxes.FirstOrDefault();
        return new InboundEmail
        {
            TenantId = mailbox.TenantId,
            MailboxId = mailbox.Id,
            MessageId = Truncate(messageId, 512),
            FromAddress = Truncate(from?.Address ?? "", 256),
            FromName = string.IsNullOrWhiteSpace(from?.Name) ? null : Truncate(from.Name, 256),
            Subject = Truncate(envelope?.Subject ?? "", 1000),
            SentAt = envelope?.Date?.UtcDateTime,
            Status = status,
            Details = details,
            ProcessedAt = status == InboundEmailStatus.RECEIVED ? null : DateTime.UtcNow,
        };
    }

    private static string? NormalizeId(string? messageId)
    {
        var id = messageId?.Trim().Trim('<', '>').Trim();
        return string.IsNullOrEmpty(id) ? null : id;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
