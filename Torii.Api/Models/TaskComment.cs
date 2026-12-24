namespace Torii.Api.Models;

/// <summary>
/// Comment of a task's discussion (HTML from the rich text editor). Its author can edit it
/// (<see cref="EditedAt"/>) or delete it (soft delete, shown as a placeholder).
/// </summary>
public class TaskComment : TenantEntity
{
    public long ProjectTaskId { get; set; }
    public ProjectTask ProjectTask { get; set; } = null!;

    public long AuthorId { get; set; }
    public User Author { get; set; } = null!;

    public string Content { get; set; } = null!;

    /// <summary>Time of the latest edit (null = never edited).</summary>
    public DateTime? EditedAt { get; set; }
}
