using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Managers;

/// <summary>
/// Folders organizing the root tasks of a project (list view only, no business meaning).
/// Managed by every user who sees the project. Folders nest without limit and are ordered among
/// their siblings; deleting a folder soft-deletes its subfolders and sends their tasks back to
/// "no folder".
/// </summary>
public class TaskFolderManager(ToriiDbContext db, ProjectManager projects) : ToriManager(db)
{
    private IQueryable<TaskFolder> LiveOf(long projectId)
        => _dbContext.TaskFolders.Where(f => f.ProjectId == projectId && !f.IsDeleted);

    /// <summary>Every live folder of the project, flat, ordered by parent then position.</summary>
    public async Task<IReadOnlyList<TaskFolderDto>> ListAsync(string projectCode, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        return await LiveOf(project.Id)
            .AsNoTracking()
            .OrderBy(f => f.ParentId).ThenBy(f => f.Position).ThenBy(f => f.Id)
            .Select(f => new TaskFolderDto(
                f.Id, f.ParentId, f.Position, f.Name,
                f.Tasks.Count(t => !t.IsDeleted && t.ParentId == null)))
            .ToListAsync(ct);
    }

    public async Task<TaskFolderDto> CreateAsync(
        string projectCode, CreateTaskFolderRequest request, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var name = NormalizeName(request.Name);
        if (request.ParentId is { } parentId)
            await EnsureExistsAsync(project.Id, parentId, ct);

        var folder = new TaskFolder
        {
            ProjectId = project.Id,
            ParentId = request.ParentId,
            Position = await LiveOf(project.Id).CountAsync(f => f.ParentId == request.ParentId, ct),
            Name = name,
            CreatedById = userId,
            UpdatedAt = null,
        };
        _dbContext.TaskFolders.Add(folder);
        await _dbContext.SaveChangesAsync(ct);

        return new TaskFolderDto(folder.Id, folder.ParentId, folder.Position, folder.Name, 0);
    }

    public async Task<TaskFolderDto> RenameAsync(
        string projectCode, long id, RenameTaskFolderRequest request, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var folder = await FindTrackedAsync(project.Id, id, ct);

        folder.Name = NormalizeName(request.Name);
        folder.UpdatedAt = DateTime.UtcNow;
        folder.UpdatedById = userId;
        await _dbContext.SaveChangesAsync(ct);

        var taskCount = await _dbContext.ProjectTasks.CountAsync(t => t.FolderId == id && !t.IsDeleted && t.ParentId == null, ct);
        return new TaskFolderDto(folder.Id, folder.ParentId, folder.Position, folder.Name, taskCount);
    }

    /// <summary>
    /// Moves a folder into another one (or to the top level) at a position among its new siblings;
    /// old and new siblings are renumbered. 400 when the target is the folder itself or one of
    /// its subfolders.
    /// </summary>
    public async Task MoveAsync(
        string projectCode, long id, MoveTaskFolderRequest request, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var folder = await FindTrackedAsync(project.Id, id, ct);

        if (request.ParentId is { } parentId)
        {
            await EnsureExistsAsync(project.Id, parentId, ct);
            var structure = await StructureAsync(project.Id, ct);
            if (parentId == id || DescendantIds(structure, id).Contains(parentId))
                throw new ValidationException("A folder cannot be moved into itself or one of its subfolders.");
        }

        var oldParentId = folder.ParentId;
        var newSiblings = await SiblingsAsync(project.Id, request.ParentId, id, ct);
        newSiblings.Insert(Math.Min(request.Position, newSiblings.Count), folder);
        Renumber(newSiblings);
        if (oldParentId != request.ParentId)
        {
            Renumber(await SiblingsAsync(project.Id, oldParentId, id, ct));
            folder.ParentId = request.ParentId;
        }
        folder.UpdatedAt = DateTime.UtcNow;
        folder.UpdatedById = userId;
        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Soft-deletes a folder and its subfolders; their root tasks go back to "no folder", after
    /// the root tasks already there.
    /// </summary>
    public async Task DeleteAsync(string projectCode, long id, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var folder = await FindTrackedAsync(project.Id, id, ct);
        var structure = await StructureAsync(project.Id, ct);
        var ids = DescendantIds(structure, id);
        ids.Add(id);

        var now = DateTime.UtcNow;
        var subtree = await _dbContext.TaskFolders.Where(f => ids.Contains(f.Id)).ToListAsync(ct);
        foreach (var deleted in subtree)
        {
            deleted.IsDeleted = true;
            deleted.DeletedAt = now;
            deleted.DeletedById = userId;
        }

        var position = await _dbContext.ProjectTasks.CountAsync(t =>
            t.ProjectId == project.Id && !t.IsDeleted && t.ParentId == null && t.FolderId == null, ct);
        var tasks = await _dbContext.ProjectTasks
            .Where(t => t.FolderId != null && ids.Contains(t.FolderId.Value) && !t.IsDeleted)
            .OrderBy(t => t.Position).ThenBy(t => t.Id)
            .ToListAsync(ct);
        foreach (var task in tasks)
        {
            task.FolderId = null;
            task.Position = position++;
        }

        Renumber(await SiblingsAsync(project.Id, folder.ParentId, id, ct));
        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>Whether <paramref name="folderId"/> is a live folder of the project (404 otherwise).</summary>
    public async Task EnsureExistsAsync(long projectId, long folderId, CancellationToken ct = default)
    {
        if (!await LiveOf(projectId).AnyAsync(f => f.Id == folderId, ct))
            throw NotFoundException.For("Task folder", folderId);
    }

    /// <summary>Structure of one live folder, enough to walk the tree.</summary>
    private sealed record FolderNode(long Id, long? ParentId);

    private Task<List<FolderNode>> StructureAsync(long projectId, CancellationToken ct)
        => LiveOf(projectId).Select(f => new FolderNode(f.Id, f.ParentId)).ToListAsync(ct);

    private static List<long> DescendantIds(List<FolderNode> structure, long id)
    {
        var ids = new List<long>();
        var pending = new Stack<long>([id]);
        while (pending.TryPop(out var current))
            foreach (var child in structure.Where(f => f.ParentId == current))
            {
                ids.Add(child.Id);
                pending.Push(child.Id);
            }
        return ids;
    }

    private Task<List<TaskFolder>> SiblingsAsync(long projectId, long? parentId, long excludedId, CancellationToken ct)
        => LiveOf(projectId)
            .Where(f => f.ParentId == parentId && f.Id != excludedId)
            .OrderBy(f => f.Position).ThenBy(f => f.Id)
            .ToListAsync(ct);

    private static void Renumber(List<TaskFolder> siblings)
    {
        for (var i = 0; i < siblings.Count; i++)
            siblings[i].Position = i;
    }

    private async Task<TaskFolder> FindTrackedAsync(long projectId, long id, CancellationToken ct)
        => await LiveOf(projectId).FirstOrDefaultAsync(f => f.Id == id, ct)
           ?? throw NotFoundException.For("Task folder", id);

    private static string NormalizeName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length > 0
            ? trimmed
            : throw new ValidationException(
                new Dictionary<string, string[]> { ["name"] = ["Name is required."] });
    }
}
