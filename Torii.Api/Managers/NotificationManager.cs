using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Managers;

/// <summary>
/// In-app notifications: created when a message lands in a channel (new ticket / channel,
/// reply or forward), for every member of the channel's parties but its author, and when
/// someone requests an account, for every super admin; listed / counted / marked read by their
/// recipient. Each notification belongs to a tenant (R38): the tenant of the recipient's party
/// for messages (a user in two tenants of a shared channel gets one per tenant), null for the
/// platform ones (account requests). A tenant's bell lists its notifications plus the platform
/// ones. A message notification is only shown while its channel is still visible to the
/// recipient through a party of that tenant, so a removed member stops seeing message previews;
/// an account request only while it is still pending.
/// </summary>
public partial class NotificationManager(ToriiDbContext db, ITenantContext tenant) : ToriManager(db)
{
    public const int DefaultTake = 20;
    public const int MaxTake = 50;
    private const int PreviewLength = 140;

    /// <summary>
    /// The user's notifications of <paramref name="tenantId"/> plus the platform ones (only the
    /// platform ones when null) that are still relevant to them (see the class summary).
    /// </summary>
    private IQueryable<Notification> QueryFor(long userId, long? tenantId) =>
        _dbContext.Notifications.Where(n =>
            n.UserId == userId &&
            (n.TenantId == null || n.TenantId == tenantId) &&
            ((n.Type == NotificationType.MESSAGE_POSTED &&
              !n.TicketChannel!.IsDeleted &&
              n.TicketChannel.Participants.Any(p =>
                  p.Party.TenantId == n.TenantId && !p.Party.IsDeleted && p.Party.Members.Any(u => u.Id == userId))) ||
             (n.Type == NotificationType.ACCOUNT_REQUESTED &&
              n.Actor.Status == AccountStatus.PENDING && !n.Actor.IsDeleted) ||
             ((n.Type == NotificationType.TASK_ASSIGNED || n.Type == NotificationType.TASK_COMMENTED) &&
              n.TenantId != null && !n.ProjectTask!.IsDeleted && !n.ProjectTask.Project.IsDeleted &&
              // Tasks and memberships are tenant-filtered on the context (= the notification's tenant).
              _dbContext.TenantMembers.Any(m => m.UserId == userId && m.IsActive && !m.IsDeleted))));

    /// <summary>Tells <paramref name="userIds"/> that <paramref name="actorId"/> made them responsibles of a task.</summary>
    public async Task NotifyTaskAssignedAsync(
        long taskId, IEnumerable<long> userIds, long actorId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var created = userIds.Select(userId => new Notification
        {
            UserId = userId,
            TenantId = tenant.TenantId,
            Type = NotificationType.TASK_ASSIGNED,
            ProjectTaskId = taskId,
            ActorId = actorId,
            CreatedAt = now,
        }).ToList();
        if (created.Count == 0)
            return;

        _dbContext.Notifications.AddRange(created);
        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Notifies the comment <paramref name="commentId"/> to the task's active responsibles but its
    /// author, coalesced per task like channel messages. The author's own unread comment
    /// notification of the task is marked read.
    /// </summary>
    public async Task NotifyTaskCommentAsync(long taskId, long commentId, long authorId, CancellationToken ct = default)
    {
        var recipientIds = await _dbContext.ProjectTaskResponsibles
            .Where(r => r.ProjectTaskId == taskId && r.UserId != authorId && r.User.IsActive && !r.User.IsDeleted)
            .Select(r => r.UserId)
            .ToListAsync(ct);

        var unread = await _dbContext.Notifications
            .Where(n => n.ProjectTaskId == taskId && n.ReadAt == null && n.Type == NotificationType.TASK_COMMENTED)
            .Where(n => recipientIds.Contains(n.UserId) || n.UserId == authorId)
            .ToListAsync(ct);
        var unreadByUser = unread.ToDictionary(n => n.UserId);

        var now = DateTime.UtcNow;
        if (unreadByUser.TryGetValue(authorId, out var own))
            own.ReadAt = now;

        foreach (var userId in recipientIds)
        {
            if (unreadByUser.TryGetValue(userId, out var existing))
            {
                existing.Count++;
                existing.LastTaskCommentId = commentId;
                existing.ActorId = authorId;
                existing.CreatedAt = now;
            }
            else
            {
                _dbContext.Notifications.Add(new Notification
                {
                    UserId = userId,
                    TenantId = tenant.TenantId,
                    Type = NotificationType.TASK_COMMENTED,
                    ProjectTaskId = taskId,
                    LastTaskCommentId = commentId,
                    ActorId = authorId,
                    CreatedAt = now,
                });
            }
        }

        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>Tells every active super admin that <paramref name="requesterId"/> requested an account.</summary>
    public async Task NotifyAccountRequestAsync(long requesterId, CancellationToken ct = default)
    {
        var adminIds = await _dbContext.Users
            .Where(u => u.IsSuperAdmin && u.IsActive && !u.IsDeleted)
            .Select(u => u.Id)
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        _dbContext.Notifications.AddRange(adminIds.Select(adminId => new Notification
        {
            UserId = adminId,
            Type = NotificationType.ACCOUNT_REQUESTED,
            ActorId = requesterId,
            CreatedAt = now,
        }));
        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>Removes the notifications of an account request, once it is approved or declined.</summary>
    public Task RemoveAccountRequestAsync(long requesterId, CancellationToken ct = default)
        => _dbContext.Notifications
            .Where(n => n.Type == NotificationType.ACCOUNT_REQUESTED && n.ActorId == requesterId)
            .ExecuteDeleteAsync(ct);

    /// <summary>
    /// Notifies the message <paramref name="messageId"/>, just saved in <paramref name="channelId"/>
    /// by <paramref name="authorId"/>, to the members of the channel's live parties, once per
    /// (recipient, tenant of their party): an unread notification of the same channel and tenant
    /// is bumped, otherwise one is created. The author's own unread notifications of the channel
    /// are marked read (replying means the channel was read).
    /// </summary>
    public async Task NotifyMessageAsync(
        long ticketId, long channelId, long messageId, long authorId, CancellationToken ct = default)
    {
        var recipients = await _dbContext.ChannelParticipants
            .Where(p => p.TicketChannelId == channelId && !p.Party.IsDeleted)
            .SelectMany(p => p.Party.Members, (p, u) => new { u.Id, u.IsActive, u.IsDeleted, p.Party.TenantId })
            .Where(r => r.Id != authorId && r.IsActive && !r.IsDeleted)
            .Select(r => new { UserId = r.Id, r.TenantId })
            .Distinct()
            .ToListAsync(ct);
        var recipientIds = recipients.Select(r => r.UserId).Distinct().ToList();

        var unread = await _dbContext.Notifications
            .Where(n => n.TicketChannelId == channelId && n.ReadAt == null && n.Type == NotificationType.MESSAGE_POSTED)
            .Where(n => recipientIds.Contains(n.UserId) || n.UserId == authorId)
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        foreach (var own in unread.Where(n => n.UserId == authorId))
            own.ReadAt = now;

        var unreadByRecipient = unread
            .Where(n => n.UserId != authorId)
            .ToDictionary(n => (n.UserId, n.TenantId));
        foreach (var recipient in recipients)
        {
            if (unreadByRecipient.TryGetValue((recipient.UserId, recipient.TenantId), out var existing))
            {
                existing.Count++;
                existing.LastMessageId = messageId;
                existing.ActorId = authorId;
                existing.CreatedAt = now;
            }
            else
            {
                _dbContext.Notifications.Add(new Notification
                {
                    UserId = recipient.UserId,
                    TenantId = recipient.TenantId,
                    Type = NotificationType.MESSAGE_POSTED,
                    TicketId = ticketId,
                    TicketChannelId = channelId,
                    LastMessageId = messageId,
                    ActorId = authorId,
                    CreatedAt = now,
                });
            }
        }

        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Latest notifications of <paramref name="tenantId"/> plus the platform ones (only those when
    /// null), newest first (<paramref name="unreadOnly"/> hides read ones). Ticket fields are those
    /// of the notification's tenant (its number), counterparts are the parties that are not the
    /// user's in that tenant.
    /// </summary>
    public async Task<NotificationListDto> ListAsync(
        long userId, long? tenantId, bool unreadOnly, int? take, CancellationToken ct = default)
    {
        var query = QueryFor(userId, tenantId).AsNoTracking();
        if (unreadOnly)
            query = query.Where(n => n.ReadAt == null);

        var rows = await query
            .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
            .Take(Math.Clamp(take ?? DefaultTake, 1, MaxTake))
            .Select(n => new
            {
                n.Id,
                n.Type,
                TicketNumber = n.Ticket == null
                    ? null
                    : n.Ticket.TenantTickets.Where(tt => tt.TenantId == n.TenantId).Select(tt => tt.Number).FirstOrDefault(),
                TicketReference = n.Ticket == null ? null : n.Ticket.Reference,
                TicketTitle = n.Ticket == null ? null : n.Ticket.Title,
                n.TicketChannelId,
                IsInternal = n.TicketChannel != null && n.TicketChannel.IsInternal,
                IsNewTicket = n.LastMessageId != null &&
                              !n.TicketChannel!.Messages.Any(m => m.Id < n.LastMessageId),
                Counterparts = n.TicketChannel == null
                    ? new List<string>()
                    : n.TicketChannel.Participants
                        .Where(p => p.Party.TenantId != n.TenantId || !p.Party.Members.Any(u => u.Id == userId))
                        .Select(p => p.Party.Name)
                        .ToList(),
                Actor = new UserRefDto(n.Actor.Id, n.Actor.DisplayName, n.Actor.AvatarUrl),
                ActorEmail = n.Actor.Email,
                Content = n.LastMessage == null ? null : n.LastMessage.Content,
                ForwardedContent = n.LastMessage == null || n.LastMessage.ForwardedFrom == null
                    ? null
                    : n.LastMessage.ForwardedFrom.Content,
                ProjectCode = n.ProjectTask == null ? null : n.ProjectTask.Project.Code,
                TaskCode = n.ProjectTask == null ? null : n.ProjectTask.Code,
                TaskTitle = n.ProjectTask == null ? null : n.ProjectTask.Title,
                TaskComment = n.LastTaskComment == null || n.LastTaskComment.IsDeleted ? null : n.LastTaskComment.Content,
                n.Count,
                n.CreatedAt,
                n.ReadAt,
            })
            .ToListAsync(ct);

        var items = rows
            .Select(n =>
            {
                var preview = n.Type switch
                {
                    NotificationType.ACCOUNT_REQUESTED => n.ActorEmail,
                    NotificationType.TASK_ASSIGNED => n.TaskTitle ?? "",
                    NotificationType.TASK_COMMENTED => Excerpt(n.TaskComment ?? ""),
                    _ => Excerpt(n.Content ?? ""),
                };
                if (preview.Length == 0 && n.ForwardedContent is not null)
                    preview = Excerpt(n.ForwardedContent);
                return new NotificationDto(
                    n.Id, n.Type, n.TicketNumber, n.TicketReference, n.TicketTitle, n.TicketChannelId,
                    string.Join(", ", n.Counterparts.Order()),
                    n.Actor, preview, n.ForwardedContent is not null, n.IsInternal, n.IsNewTicket, n.Count, n.CreatedAt, n.ReadAt,
                    n.ProjectCode, n.TaskCode, n.TaskTitle);
            })
            .ToList();

        return new NotificationListDto(items, await CountUnreadAsync(userId, tenantId, ct));
    }

    public Task<int> CountUnreadAsync(long userId, long? tenantId, CancellationToken ct = default)
        => QueryFor(userId, tenantId).CountAsync(n => n.ReadAt == null, ct);

    public async Task<UnreadSummaryDto> GetUnreadSummaryAsync(long userId, long? tenantId, CancellationToken ct = default)
    {
        var unread = QueryFor(userId, tenantId).Where(n => n.ReadAt == null);
        return new UnreadSummaryDto(
            await unread.CountAsync(ct),
            await unread.MaxAsync(n => (DateTime?)n.CreatedAt, ct));
    }

    /// <summary>Marks one notification read (404 when it is not the user's).</summary>
    public async Task MarkReadAsync(long userId, long id, CancellationToken ct = default)
    {
        var updated = await _dbContext.Notifications
            .Where(n => n.Id == id && n.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, n => n.ReadAt ?? DateTime.UtcNow), ct);
        if (updated == 0)
            throw Exceptions.NotFoundException.For("Notification", id);
    }

    /// <summary>Marks the user's notifications of a channel read (when the channel is viewed).</summary>
    public Task MarkChannelReadAsync(long userId, long channelId, CancellationToken ct = default)
        => _dbContext.Notifications
            .Where(n => n.UserId == userId && n.TicketChannelId == channelId && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, DateTime.UtcNow), ct);

    /// <summary>Marks the user's notifications of a task read (when the task is viewed).</summary>
    public Task MarkTaskReadAsync(long userId, string taskCode, CancellationToken ct = default)
        => _dbContext.Notifications
            .Where(n => n.UserId == userId && n.ProjectTask!.Code == taskCode && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, DateTime.UtcNow), ct);

    /// <summary>Marks read the notifications of the tenant and the platform ones (only those when null).</summary>
    public Task MarkAllReadAsync(long userId, long? tenantId, CancellationToken ct = default)
        => _dbContext.Notifications
            .Where(n => n.UserId == userId && n.ReadAt == null && (n.TenantId == null || n.TenantId == tenantId))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, DateTime.UtcNow), ct);

    /// <summary>Plain-text excerpt of rich text (tags stripped, whitespace collapsed).</summary>
    private static string Excerpt(string html)
    {
        var text = Whitespace().Replace(WebUtility.HtmlDecode(HtmlTag().Replace(html, " ")), " ").Trim();
        return text.Length > PreviewLength ? text[..PreviewLength].TrimEnd() + "…" : text;
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
