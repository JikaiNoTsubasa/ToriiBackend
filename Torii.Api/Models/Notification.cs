namespace Torii.Api.Models;

/// <summary>Kind of in-app notification.</summary>
public enum NotificationType
{
    /// <summary>Someone posted (or forwarded) a message in a channel the user takes part in.</summary>
    MESSAGE_POSTED,

    /// <summary>
    /// Someone requested an account (sent to every administrator). <see cref="Notification.Actor"/>
    /// is the requester; no ticket fields. Removed once the request is approved or declined.
    /// </summary>
    ACCOUNT_REQUESTED,

    /// <summary>
    /// The user was made a responsible of <see cref="Notification.ProjectTask"/> by
    /// <see cref="Notification.Actor"/>. Not coalesced.
    /// </summary>
    TASK_ASSIGNED,

    /// <summary>
    /// Someone commented a task the user is responsible for. Unread ones are coalesced per task
    /// (<see cref="Notification.LastTaskComment"/> = latest comment).
    /// </summary>
    TASK_COMMENTED,
}

/// <summary>
/// In-app notification of a user. Unread MESSAGE_POSTED notifications are coalesced per
/// channel: a new message bumps <see cref="Count"/>, <see cref="LastMessage"/>,
/// <see cref="Actor"/> and <see cref="CreatedAt"/> instead of adding a row.
/// The ticket fields are set for MESSAGE_POSTED only, the task fields for the TASK_* types.
/// </summary>
public class Notification
{
    public long Id { get; set; }

    /// <summary>Recipient.</summary>
    public long UserId { get; set; }
    public User User { get; set; } = null!;

    public NotificationType Type { get; set; }

    /// <summary>
    /// Tenant the notification belongs to: the tenant of the recipient's party (ticket
    /// notifications) or of the project (task notifications); null for platform notifications
    /// (ACCOUNT_REQUESTED). Links are built with this tenant's slug and ticket number.
    /// </summary>
    public long? TenantId { get; set; }
    public Tenant? Tenant { get; set; }

    public long? TicketId { get; set; }
    public Ticket? Ticket { get; set; }

    public long? TicketChannelId { get; set; }
    public TicketChannel? TicketChannel { get; set; }

    /// <summary>Latest message notified (shown as the preview).</summary>
    public long? LastMessageId { get; set; }
    public TicketMessage? LastMessage { get; set; }

    /// <summary>Task concerned (TASK_ASSIGNED / TASK_COMMENTED).</summary>
    public long? ProjectTaskId { get; set; }
    public ProjectTask? ProjectTask { get; set; }

    /// <summary>TASK_COMMENTED: latest comment notified (shown as the preview).</summary>
    public long? LastTaskCommentId { get; set; }
    public TaskComment? LastTaskComment { get; set; }

    /// <summary>Author of the latest message, or the requester of an account.</summary>
    public long ActorId { get; set; }
    public User Actor { get; set; } = null!;

    /// <summary>Messages covered by this notification since it was last read.</summary>
    public int Count { get; set; } = 1;

    /// <summary>Time of the latest message notified.</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Null while unread.</summary>
    public DateTime? ReadAt { get; set; }
}
