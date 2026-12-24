using System.ComponentModel.DataAnnotations;
using Torii.Api.Models;

namespace Torii.Api.Dtos;

/// <summary>Mailbox settings as shown to administrators: never the secret, only whether one is set.</summary>
public record InboundMailboxDto(
    long Id,
    string Name,
    bool Enabled,
    string Host,
    int Port,
    MailSecurity Security,
    MailAuthMethod AuthMethod,
    string Username,
    bool HasSecret,
    string? MicrosoftTenantId,
    string? ClientId,
    string Folder,
    string? ProcessedFolder,
    PartyRefDto TargetParty,
    PartyRefDto? DefaultSourceParty,
    TicketType DefaultType,
    TicketPriority DefaultPriority,
    int PollIntervalMinutes,
    bool RequireSenderAuthentication,
    DateTime? LastPolledAt,
    DateTime? LastSuccessAt,
    string? LastError,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

/// <summary>
/// Creates or updates a mailbox. <see cref="Secret"/> (password or client secret) left empty on
/// an update keeps the current one.
/// </summary>
public record InboundMailboxRequest(
    [Required, MaxLength(100)] string Name,
    bool Enabled,
    [Required, MaxLength(255)] string Host,
    [Range(1, 65535)] int Port,
    MailSecurity Security,
    MailAuthMethod AuthMethod,
    [Required, MaxLength(256)] string Username,
    [MaxLength(1024)] string? Secret,
    [MaxLength(64)] string? MicrosoftTenantId,
    [MaxLength(64)] string? ClientId,
    [Required, MaxLength(255)] string Folder,
    [MaxLength(255)] string? ProcessedFolder,
    [Range(1, long.MaxValue)] long TargetPartyId,
    long? DefaultSourcePartyId,
    TicketType DefaultType = TicketType.REQUEST,
    TicketPriority DefaultPriority = TicketPriority.MEDIUM,
    [Range(1, 1440)] int PollIntervalMinutes = 5,
    bool RequireSenderAuthentication = true);

/// <summary>Connection test: the folder was opened, with its message counts.</summary>
public record InboundMailboxTestResultDto(string Folder, int MessageCount, int UnreadCount);

/// <summary>Outcome of one poll of a mailbox (<see cref="Error"/>: the connection / folder failed).</summary>
public record InboundPollResultDto(int Read, int TicketsCreated, int RepliesAdded, int Rejected, int Failed, string? Error);

/// <summary>An email read from a mailbox (admin log); <see cref="TicketNumber"/> = the tenant's number.</summary>
public record InboundEmailDto(
    long Id,
    long MailboxId,
    string MessageId,
    string FromAddress,
    string? FromName,
    string Subject,
    DateTime? SentAt,
    DateTime ReceivedAt,
    DateTime? ProcessedAt,
    InboundEmailStatus Status,
    string? Details,
    int Attempts,
    long RawSize,
    UserRefDto? Author,
    string? TicketNumber);
