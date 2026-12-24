namespace Torii.Api.Models;

/// <summary>
/// Time booked on a task by one of its responsibles (<c>CreatedById</c> = <see cref="UserId"/>).
/// Hidden with its task when the task is deleted.
/// </summary>
public class TimeEntry : TenantEntity
{
    public long ProjectTaskId { get; set; }
    public ProjectTask ProjectTask { get; set; } = null!;

    /// <summary>User who did the work (and booked it).</summary>
    public long UserId { get; set; }
    public User User { get; set; } = null!;

    /// <summary>Day the work was done.</summary>
    public DateOnly WorkDate { get; set; }

    /// <summary>Duration, 1 to 1440 minutes.</summary>
    public int Minutes { get; set; }

    public string? Comment { get; set; }
}
