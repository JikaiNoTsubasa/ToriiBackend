namespace Torii.Api.Models;

/// <summary>
/// Folder organizing the root tasks of a project in the list view (no business meaning: no
/// time, no permission). Folders nest without limit (<see cref="ParentId"/>) and are ordered
/// among their siblings by <see cref="Position"/>. Deleting a folder deletes its subfolders;
/// their tasks go back to "no folder".
/// </summary>
public class TaskFolder : TenantEntity
{
    public long ProjectId { get; set; }
    public Project Project { get; set; } = null!;

    /// <summary>Parent folder (null = top level).</summary>
    public long? ParentId { get; set; }
    public TaskFolder? Parent { get; set; }
    public ICollection<TaskFolder> Children { get; set; } = [];

    /// <summary>0-based rank among the live sibling folders, contiguous.</summary>
    public int Position { get; set; }

    public string Name { get; set; } = null!;

    /// <summary>Root tasks filed in the folder.</summary>
    public ICollection<ProjectTask> Tasks { get; set; } = [];
}
