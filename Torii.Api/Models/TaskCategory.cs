namespace Torii.Api.Models;

/// <summary>
/// Category of the tasks of one project, managed by the project's members. Names are unique
/// per project among live categories; a category used by a live task, or the last live
/// category of a project, cannot be deleted.
/// </summary>
public class TaskCategory : TenantEntity
{
    /// <summary>Categories given to every new project.</summary>
    public static readonly string[] DefaultNames = ["Other", "Frontend", "Backend"];

    /// <summary>Category preselected for a new task when it exists.</summary>
    public const string PreferredDefaultName = "Other";

    public long ProjectId { get; set; }
    public Project Project { get; set; } = null!;

    public string Name { get; set; } = null!;

    public ICollection<ProjectTask> Tasks { get; set; } = [];
}
