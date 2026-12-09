namespace Torii.Api.Models;

/// <summary>
/// User assigned to a task. Removing a responsible deletes the row: the history lives in the
/// task's activity feed (RESPONSIBLE_ADDED / RESPONSIBLE_REMOVED).
/// </summary>
public class ProjectTaskResponsible
{
    public long ProjectTaskId { get; set; }
    public ProjectTask ProjectTask { get; set; } = null!;

    public long UserId { get; set; }
    public User User { get; set; } = null!;

    public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
    public long AssignedById { get; set; }
}
