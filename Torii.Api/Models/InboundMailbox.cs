namespace Torii.Api.Models;

/// <summary>How the connection to the IMAP server is secured.</summary>
public enum MailSecurity
{
    /// <summary>TLS from the start (usually port 993).</summary>
    SSL_ON_CONNECT,

    /// <summary>Plain connection upgraded with STARTTLS (usually port 143).</summary>
    START_TLS,

    /// <summary>No encryption: local test servers only.</summary>
    NONE,
}

/// <summary>How Torii signs in to the mailbox.</summary>
public enum MailAuthMethod
{
    /// <summary>Username + password (or app password).</summary>
    PASSWORD,

    /// <summary>
    /// Microsoft 365: OAuth2 client credentials (app registration with the
    /// <c>IMAP.AccessAsApp</c> permission); the secret is the client secret.
    /// </summary>
    MICROSOFT_OAUTH2,
}

/// <summary>
/// IMAP mailbox read periodically by <c>InboundEmailWorker</c>: each unread email from a known
/// user becomes a ticket to <see cref="TargetParty"/> (or a reply when it refers to an existing
/// ticket). Belongs to a tenant, edited by its tenant admins; <see cref="Entity.IsActive"/> turns
/// the polling on and off.
/// </summary>
public class InboundMailbox : TenantEntity
{
    /// <summary>Label shown in the admin screens.</summary>
    public string Name { get; set; } = null!;

    public string Host { get; set; } = null!;
    public int Port { get; set; } = 993;
    public MailSecurity Security { get; set; } = MailSecurity.SSL_ON_CONNECT;

    public MailAuthMethod AuthMethod { get; set; } = MailAuthMethod.PASSWORD;

    /// <summary>IMAP login (the mailbox address for Microsoft 365).</summary>
    public string Username { get; set; } = null!;

    /// <summary>
    /// Password or client secret, encrypted with ASP.NET Data Protection (never returned by the API).
    /// </summary>
    public string? ProtectedSecret { get; set; }

    /// <summary>Microsoft 365 only: directory (tenant) id.</summary>
    public string? MicrosoftTenantId { get; set; }

    /// <summary>Microsoft 365 only: application (client) id.</summary>
    public string? ClientId { get; set; }

    /// <summary>Folder read for unread emails.</summary>
    public string Folder { get; set; } = "INBOX";

    /// <summary>Folder processed emails are moved to; null keeps them in place (marked read).</summary>
    public string? ProcessedFolder { get; set; }

    /// <summary>Party of the mailbox's tenant (usually a team) receiving the tickets created from it.</summary>
    public long TargetPartyId { get; set; }
    public Party TargetParty { get; set; } = null!;

    /// <summary>
    /// Source party used when the sender belongs to several parties allowed to send to the
    /// target; without it such an email is rejected as ambiguous.
    /// </summary>
    public long? DefaultSourcePartyId { get; set; }
    public Party? DefaultSourceParty { get; set; }

    public TicketType DefaultType { get; set; } = TicketType.REQUEST;
    public TicketPriority DefaultPriority { get; set; } = TicketPriority.MEDIUM;

    /// <summary>Minutes between two polls.</summary>
    public int PollIntervalMinutes { get; set; } = 5;

    /// <summary>
    /// Rejects emails whose sender is not authenticated (DMARC, or DKIM / SPF aligned with the
    /// From domain) according to the receiving server's <c>Authentication-Results</c> header.
    /// </summary>
    public bool RequireSenderAuthentication { get; set; } = true;

    public DateTime? LastPolledAt { get; set; }
    public DateTime? LastSuccessAt { get; set; }

    /// <summary>Error of the last poll (null when it succeeded).</summary>
    public string? LastError { get; set; }

    public ICollection<InboundEmail> Emails { get; set; } = [];
}
