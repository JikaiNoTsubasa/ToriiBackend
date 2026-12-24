namespace Torii.Api.Models;

/// <summary>
/// Attachment of a <see cref="StoredFile"/> to a task. <c>CreatedById</c> is the uploader, the
/// only one allowed to remove it (soft delete of the link; the stored file is kept).
/// </summary>
public class TaskFile : TenantEntity
{
    public long ProjectTaskId { get; set; }
    public ProjectTask ProjectTask { get; set; } = null!;

    public long StoredFileId { get; set; }
    public StoredFile StoredFile { get; set; } = null!;
}
