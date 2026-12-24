namespace Torii.Api.Models;

/// <summary>Outcome of an email read from an <see cref="InboundMailbox"/>.</summary>
public enum InboundEmailStatus
{
    /// <summary>Stored, not processed yet.</summary>
    RECEIVED,

    /// <summary>A new ticket was created.</summary>
    TICKET_CREATED,

    /// <summary>Added as a message to an existing ticket.</summary>
    REPLY_ADDED,

    /// <summary>Deliberately ignored (unknown sender, automatic reply, no route…): see the details.</summary>
    REJECTED,

    /// <summary>Processing crashed; retried on the next polls, then left for an administrator.</summary>
    FAILED,
}

/// <summary>
/// Log of an email read from a mailbox: deduplicates emails (by Message-ID), keeps the raw
/// <c>.eml</c> in the file storage for inspection and retry, and links the ticket it produced.
/// </summary>
public class InboundEmail : ITenantOwned
{
    public long Id { get; set; }

    /// <summary>Tenant of the mailbox (denormalized so the tenant query filter applies).</summary>
    public long TenantId { get; set; }

    public long MailboxId { get; set; }
    public InboundMailbox Mailbox { get; set; } = null!;

    /// <summary>Message-ID header (without the angle brackets), or a synthetic one when missing.</summary>
    public string MessageId { get; set; } = null!;

    public string FromAddress { get; set; } = null!;
    public string? FromName { get; set; }
    public string Subject { get; set; } = "";

    /// <summary>Date header of the email.</summary>
    public DateTime? SentAt { get; set; }

    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedAt { get; set; }

    public InboundEmailStatus Status { get; set; } = InboundEmailStatus.RECEIVED;

    /// <summary>Why it was rejected / failed, or notes (e.g. attachments that were skipped).</summary>
    public string? Details { get; set; }

    /// <summary>Number of processing attempts.</summary>
    public int Attempts { get; set; }

    /// <summary>Storage key of the raw email (<c>IFileStorage</c>).</summary>
    public string? RawStorageKey { get; set; }
    public long RawSize { get; set; }

    /// <summary>Known user who sent it.</summary>
    public long? AuthorId { get; set; }
    public User? Author { get; set; }

    /// <summary>Ticket created or replied to.</summary>
    public long? TicketId { get; set; }
    public Ticket? Ticket { get; set; }

    public long? TicketMessageId { get; set; }
    public TicketMessage? TicketMessage { get; set; }
}
