namespace Torii.Api.Models;

/// <summary>Kind of event recorded in a task's activity history.</summary>
public enum TaskActivityType
{
    CREATED,

    /// <summary>From <see cref="TaskActivity.FromStatus"/> to <see cref="TaskActivity.ToStatus"/>.</summary>
    STATUS_CHANGED,

    /// <summary>From <see cref="TaskActivity.FromCategoryId"/> to <see cref="TaskActivity.ToCategoryId"/>.</summary>
    CATEGORY_CHANGED,

    /// <summary>From <see cref="TaskActivity.FromMinutes"/> to <see cref="TaskActivity.ToMinutes"/> (either may be null).</summary>
    ESTIMATE_CHANGED,

    /// <summary><see cref="TaskActivity.UserId"/> became a responsible.</summary>
    RESPONSIBLE_ADDED,

    /// <summary><see cref="TaskActivity.UserId"/> is no longer a responsible.</summary>
    RESPONSIBLE_REMOVED,

    /// <summary>
    /// Parent changed from <see cref="TaskActivity.FromParentId"/> to <see cref="TaskActivity.ToParentId"/>
    /// (null = root). Not recorded for a reorder within the same parent.
    /// </summary>
    MOVED,

    /// <summary><see cref="TaskActivity.TaskFile"/> was uploaded (<see cref="TaskActivity.FileName"/> kept).</summary>
    FILE_UPLOADED,

    /// <summary><see cref="TaskActivity.TaskFile"/> was removed (<see cref="TaskActivity.FileName"/> kept).</summary>
    FILE_DELETED,
}

/// <summary>
/// Immutable event of a task's history (who did what, when), written in the same transaction
/// as the change. Only the fields relevant to <see cref="Type"/> are set.
/// </summary>
public class TaskActivity : ITenantOwned
{
    public long Id { get; set; }

    /// <summary>Tenant of the task (denormalized so the tenant query filter applies).</summary>
    public long TenantId { get; set; }

    public long ProjectTaskId { get; set; }
    public ProjectTask ProjectTask { get; set; } = null!;

    public TaskActivityType Type { get; set; }

    public long ActorId { get; set; }
    public User Actor { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ProjectTaskStatus? FromStatus { get; set; }
    public ProjectTaskStatus? ToStatus { get; set; }

    public long? FromCategoryId { get; set; }
    public TaskCategory? FromCategory { get; set; }
    public long? ToCategoryId { get; set; }
    public TaskCategory? ToCategory { get; set; }

    public int? FromMinutes { get; set; }
    public int? ToMinutes { get; set; }

    /// <summary>RESPONSIBLE_ADDED / RESPONSIBLE_REMOVED: the user concerned.</summary>
    public long? UserId { get; set; }
    public User? User { get; set; }

    public long? FromParentId { get; set; }
    public ProjectTask? FromParent { get; set; }
    public long? ToParentId { get; set; }
    public ProjectTask? ToParent { get; set; }

    public long? TaskFileId { get; set; }
    public TaskFile? TaskFile { get; set; }

    /// <summary>FILE_UPLOADED / FILE_DELETED: file name at the time of the event.</summary>
    public string? FileName { get; set; }
}
