using System.Linq.Expressions;
using MailKit;
using MailKit.Search;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;
using Torii.Api.Services;
using Torii.Api.Services.InboundMail;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Managers;

/// <summary>
/// Inbound mailboxes (emails → tickets) of the tenant context (tenant-filtered by EF), edited by
/// its tenant admins: settings, connection test,
/// immediate poll, log of the emails read, retry and raw download. Deletion is a soft delete.
/// </summary>
public class InboundMailboxManager(
    ToriiDbContext db,
    ITenantContext tenant,
    TicketEdgeManager edges,
    MailSecretProtector secrets,
    ImapConnector connector,
    InboundMailboxPoller poller,
    InboundMailboxLocks locks,
    IFileStorage storage,
    ILogger<InboundMailboxManager> logger) : ToriManager(db)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    private IQueryable<InboundMailbox> Live => _dbContext.InboundMailboxes.Where(m => !m.IsDeleted);

    public async Task<IReadOnlyList<InboundMailboxDto>> ListAsync(CancellationToken ct = default)
        => await Live.AsNoTracking().OrderBy(m => m.Name).Select(ToDto).ToListAsync(ct);

    public async Task<InboundMailboxDto> GetDtoAsync(long id, CancellationToken ct = default)
        => await Live.AsNoTracking().Where(m => m.Id == id).Select(ToDto).FirstOrDefaultAsync(ct)
           ?? throw NotFoundException.For("Inbound mailbox", id);

    public async Task<InboundMailboxDto> CreateAsync(InboundMailboxRequest request, long actorId, CancellationToken ct = default)
    {
        var mailbox = new InboundMailbox { CreatedById = actorId, UpdatedAt = null };
        await ApplyAsync(mailbox, request, ct);
        _dbContext.InboundMailboxes.Add(mailbox);
        await _dbContext.SaveChangesAsync(ct);

        logger.LogInformation("Inbound mailbox {MailboxId} ({Name}) created by user {ActorId}.", mailbox.Id, mailbox.Name, actorId);
        return await GetDtoAsync(mailbox.Id, ct);
    }

    public async Task<InboundMailboxDto> UpdateAsync(long id, InboundMailboxRequest request, long actorId, CancellationToken ct = default)
    {
        var mailbox = await FindAsync(id, ct);
        await ApplyAsync(mailbox, request, ct);
        mailbox.UpdatedAt = DateTime.UtcNow;
        mailbox.UpdatedById = actorId;
        await _dbContext.SaveChangesAsync(ct);

        logger.LogInformation("Inbound mailbox {MailboxId} updated by user {ActorId} (enabled: {Enabled}).", id, actorId, mailbox.IsActive);
        return await GetDtoAsync(id, ct);
    }

    /// <summary>Soft delete: polling stops, the email log is kept.</summary>
    public async Task DeleteAsync(long id, long actorId, CancellationToken ct = default)
    {
        var mailbox = await FindAsync(id, ct);
        var now = DateTime.UtcNow;
        mailbox.IsActive = false;
        mailbox.IsDeleted = true;
        mailbox.DeletedAt = now;
        mailbox.DeletedById = actorId;
        mailbox.ProtectedSecret = null;
        await _dbContext.SaveChangesAsync(ct);
        logger.LogInformation("Inbound mailbox {MailboxId} deleted by user {ActorId}.", id, actorId);
    }

    /// <summary>Connects with the saved settings and opens the folders (502 with the server's message otherwise).</summary>
    public async Task<InboundMailboxTestResultDto> TestAsync(long id, CancellationToken ct = default)
    {
        var mailbox = await FindAsync(id, ct);
        try
        {
            using var client = await connector.ConnectAsync(mailbox, ct);
            var folder = await client.GetFolderAsync(mailbox.Folder, ct);
            if (mailbox.ProcessedFolder is not null)
                await client.GetFolderAsync(mailbox.ProcessedFolder, ct);
            await folder.OpenAsync(FolderAccess.ReadOnly, ct);
            var unread = await folder.SearchAsync(SearchQuery.NotSeen, ct);
            var result = new InboundMailboxTestResultDto(folder.FullName, folder.Count, unread.Count);
            await client.DisconnectAsync(true, ct);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new MailboxConnectionException(ex.Message, ex);
        }
    }

    /// <summary>Polls the mailbox now, even when disabled (409 while a poll is running).</summary>
    public async Task<InboundPollResultDto> PollNowAsync(long id, CancellationToken ct = default)
    {
        await FindAsync(id, ct);
        return await WithLockAsync(id, () => poller.PollAsync(id, ct));
    }

    public async Task<PagedResult<InboundEmailDto>> ListEmailsAsync(
        long mailboxId, InboundEmailStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
        await FindAsync(mailboxId, ct);
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var emails = _dbContext.InboundEmails.AsNoTracking().Where(e => e.MailboxId == mailboxId);
        if (status is not null)
            emails = emails.Where(e => e.Status == status);

        var total = await emails.CountAsync(ct);
        var items = total == 0
            ? []
            : await emails
                .OrderByDescending(e => e.ReceivedAt).ThenByDescending(e => e.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(ToEmailDto)
                .ToListAsync(ct);
        return new PagedResult<InboundEmailDto>(items, page, pageSize, total);
    }

    /// <summary>
    /// Processes a rejected or failed email again from its raw copy (e.g. once the sender's
    /// account exists). The mailbox itself is not touched.
    /// </summary>
    public async Task<InboundEmailDto> RetryAsync(long mailboxId, long emailId, CancellationToken ct = default)
    {
        var mailbox = await FindAsync(mailboxId, ct);
        var email = await _dbContext.InboundEmails.FirstOrDefaultAsync(e => e.Id == emailId && e.MailboxId == mailboxId, ct)
                    ?? throw NotFoundException.For("Inbound email", emailId);
        if (email.Status is not (InboundEmailStatus.REJECTED or InboundEmailStatus.FAILED))
            throw new ConflictException("Only rejected or failed emails can be processed again.");
        if (email.RawStorageKey is null)
            throw new ConflictException("The content of this email was not kept (too large): it cannot be processed again.");

        await WithLockAsync(mailboxId, async () =>
        {
            MimeMessage message;
            await using (var raw = storage.OpenRead(email.RawStorageKey))
                message = await MimeMessage.LoadAsync(raw, ct);
            return await poller.ProcessAsync(mailbox, email, message, ct);
        });

        return await _dbContext.InboundEmails.AsNoTracking().Where(e => e.Id == emailId).Select(ToEmailDto).FirstAsync(ct);
    }

    /// <summary>The raw email (.eml), for inspection.</summary>
    public async Task<TicketManager.FileContent> OpenRawAsync(long mailboxId, long emailId, CancellationToken ct = default)
    {
        var email = await _dbContext.InboundEmails.AsNoTracking()
                        .Where(e => e.Id == emailId && e.MailboxId == mailboxId && !e.Mailbox.IsDeleted)
                        .Select(e => new { e.RawStorageKey, e.Subject })
                        .FirstOrDefaultAsync(ct);
        if (email?.RawStorageKey is null)
            throw NotFoundException.For("Inbound email", emailId);
        var name = TicketManager.SanitizeFileName(MailContent.Title(email.Subject));
        return new TicketManager.FileContent(storage.OpenRead(email.RawStorageKey), $"{name}.eml", "message/rfc822");
    }

    private async Task<T> WithLockAsync<T>(long mailboxId, Func<Task<T>> action)
    {
        if (!locks.TryEnter(mailboxId))
            throw new ConflictException("This mailbox is being polled: try again in a moment.");
        try
        {
            return await action();
        }
        finally
        {
            locks.Release(mailboxId);
        }
    }

    private async Task<InboundMailbox> FindAsync(long id, CancellationToken ct)
        => await Live.FirstOrDefaultAsync(m => m.Id == id, ct) ?? throw NotFoundException.For("Inbound mailbox", id);

    /// <summary>Validates the request and copies it onto the mailbox (the secret only when given).</summary>
    private async Task ApplyAsync(InboundMailbox mailbox, InboundMailboxRequest request, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var name = request.Name.Trim();
        var host = request.Host.Trim();
        var username = request.Username.Trim();
        var folder = request.Folder.Trim();
        var processedFolder = string.IsNullOrWhiteSpace(request.ProcessedFolder) ? null : request.ProcessedFolder.Trim();
        var microsoftTenantId = string.IsNullOrWhiteSpace(request.MicrosoftTenantId) ? null : request.MicrosoftTenantId.Trim();
        var clientId = string.IsNullOrWhiteSpace(request.ClientId) ? null : request.ClientId.Trim();
        var secret = string.IsNullOrEmpty(request.Secret) ? null : request.Secret;

        if (name.Length == 0) errors["name"] = ["Name is required."];
        if (host.Length == 0) errors["host"] = ["Host is required."];
        if (username.Length == 0) errors["username"] = ["Username is required."];
        if (folder.Length == 0) errors["folder"] = ["Folder is required."];
        if (processedFolder is not null && processedFolder.Equals(folder, StringComparison.OrdinalIgnoreCase))
            errors["processedFolder"] = ["Must differ from the folder read."];
        if (secret is null && mailbox.ProtectedSecret is null)
            errors["secret"] = [request.AuthMethod == MailAuthMethod.MICROSOFT_OAUTH2 ? "Client secret is required." : "Password is required."];
        if (request.AuthMethod == MailAuthMethod.MICROSOFT_OAUTH2)
        {
            if (microsoftTenantId is null) errors["microsoftTenantId"] = ["Required for Microsoft 365."];
            if (clientId is null) errors["clientId"] = ["Required for Microsoft 365."];
        }

        // R36: the target is a party of this tenant; the default source any party with an edge to it.
        var partyIds = new[] { request.TargetPartyId, request.DefaultSourcePartyId ?? 0 };
        var liveParties = await _dbContext.Parties
            .Where(p => partyIds.Contains(p.Id) && !p.IsDeleted)
            .Select(p => new { p.Id, p.TenantId })
            .ToListAsync(ct);
        if (!liveParties.Any(p => p.Id == request.TargetPartyId && p.TenantId == tenant.TenantId))
            errors["targetPartyId"] = ["Unknown team or customer of this organization."];
        if (request.DefaultSourcePartyId is { } sourceId)
        {
            if (liveParties.All(p => p.Id != sourceId))
                errors["defaultSourcePartyId"] = ["Unknown team or customer."];
            else if (!await edges.CanSendAsync(sourceId, request.TargetPartyId, ct))
                errors["defaultSourcePartyId"] = ["No active ticket edge from this party to the target."];
        }

        if (errors.Count > 0)
            throw new ValidationException(errors);

        mailbox.Name = name;
        mailbox.IsActive = request.Enabled;
        mailbox.Host = host;
        mailbox.Port = request.Port;
        mailbox.Security = request.Security;
        mailbox.AuthMethod = request.AuthMethod;
        mailbox.Username = username;
        if (secret is not null)
            mailbox.ProtectedSecret = secrets.Protect(secret);
        mailbox.MicrosoftTenantId = request.AuthMethod == MailAuthMethod.MICROSOFT_OAUTH2 ? microsoftTenantId : null;
        mailbox.ClientId = request.AuthMethod == MailAuthMethod.MICROSOFT_OAUTH2 ? clientId : null;
        mailbox.Folder = folder;
        mailbox.ProcessedFolder = processedFolder;
        mailbox.TargetPartyId = request.TargetPartyId;
        mailbox.DefaultSourcePartyId = request.DefaultSourcePartyId;
        mailbox.DefaultType = request.DefaultType;
        mailbox.DefaultPriority = request.DefaultPriority;
        mailbox.PollIntervalMinutes = request.PollIntervalMinutes;
        mailbox.RequireSenderAuthentication = request.RequireSenderAuthentication;
    }

    private static readonly Expression<Func<InboundMailbox, InboundMailboxDto>> ToDto = m => new InboundMailboxDto(
        m.Id,
        m.Name,
        m.IsActive,
        m.Host,
        m.Port,
        m.Security,
        m.AuthMethod,
        m.Username,
        m.ProtectedSecret != null,
        m.MicrosoftTenantId,
        m.ClientId,
        m.Folder,
        m.ProcessedFolder,
        new PartyRefDto(m.TargetParty.Id, m.TargetParty.Name, m.TargetParty.Kind, m.TargetParty.TenantId, m.TargetParty.Tenant.Name),
        m.DefaultSourceParty == null
            ? null
            : new PartyRefDto(m.DefaultSourceParty.Id, m.DefaultSourceParty.Name, m.DefaultSourceParty.Kind, m.DefaultSourceParty.TenantId, m.DefaultSourceParty.Tenant.Name),
        m.DefaultType,
        m.DefaultPriority,
        m.PollIntervalMinutes,
        m.RequireSenderAuthentication,
        m.LastPolledAt,
        m.LastSuccessAt,
        m.LastError,
        m.CreatedAt,
        m.UpdatedAt);

    private static readonly Expression<Func<InboundEmail, InboundEmailDto>> ToEmailDto = e => new InboundEmailDto(
        e.Id,
        e.MailboxId,
        e.MessageId,
        e.FromAddress,
        e.FromName,
        e.Subject,
        e.SentAt,
        e.ReceivedAt,
        e.ProcessedAt,
        e.Status,
        e.Details,
        e.Attempts,
        e.RawSize,
        e.Author == null ? null : new UserRefDto(e.Author.Id, e.Author.DisplayName, e.Author.AvatarUrl),
        e.Ticket == null ? null : e.Ticket.TenantTickets.Where(tt => tt.TenantId == e.TenantId).Select(tt => tt.Number).FirstOrDefault());
}
