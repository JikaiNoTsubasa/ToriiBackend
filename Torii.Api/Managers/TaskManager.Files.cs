using Microsoft.EntityFrameworkCore;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Managers;

/// <summary>
/// Files attached to tasks: stored on disk once (<see cref="StoredFile"/>), linked by
/// <see cref="TaskFile"/>. Uploads and removals are recorded in the task's history; only the
/// uploader removes a file (the stored file is kept).
/// </summary>
public partial class TaskManager
{
    public async Task<IReadOnlyList<TaskFileDto>> ListFilesAsync(
        string projectCode, string taskCode, long userId, CancellationToken ct = default)
    {
        var task = await FindTaskAsync(projectCode, taskCode, userId, ct);
        return await FileDtos(task.Id, userId, onlyIds: null).ToListAsync(ct);
    }

    /// <summary>
    /// Uploads files to a task (FILE_UPLOADED activity for each). Files are written to disk
    /// first; if saving the metadata fails, the written files are removed.
    /// </summary>
    public async Task<IReadOnlyList<TaskFileDto>> UploadFilesAsync(
        string projectCode, string taskCode, IReadOnlyList<IFormFile> files, long userId, CancellationToken ct = default)
    {
        if (files.Count == 0)
            throw new ValidationException("Select at least one file to upload.");

        var maxBytes = storageOptions.Value.MaxFileSizeBytes;
        var tooLarge = files.Where(f => f.Length > maxBytes).Select(f => f.FileName).ToList();
        if (tooLarge.Count > 0)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["files"] = [$"Files must not exceed {storageOptions.Value.MaxFileSizeMb} MB: {string.Join(", ", tooLarge)}."],
            });
        if (files.Any(f => f.Length == 0))
            throw new ValidationException("Empty files cannot be uploaded.");

        var task = await FindTaskAsync(projectCode, taskCode, userId, ct);

        var written = new List<string>();
        var links = new List<TaskFile>();
        try
        {
            var now = DateTime.UtcNow;
            foreach (var file in files)
            {
                await using var content = file.OpenReadStream();
                var key = await storage.SaveAsync(tenant.TenantId, content, ct);
                written.Add(key);

                var fileName = TicketManager.SanitizeFileName(file.FileName);
                var link = new TaskFile
                {
                    ProjectTaskId = task.Id,
                    StoredFile = new StoredFile
                    {
                        TenantId = tenant.TenantId,
                        StorageKey = key,
                        FileName = fileName,
                        ContentType = string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType,
                        Size = file.Length,
                        CreatedAt = now,
                        CreatedById = userId,
                        UpdatedAt = null,
                    },
                    CreatedAt = now,
                    CreatedById = userId,
                    UpdatedAt = null,
                };
                links.Add(link);
                _dbContext.TaskFiles.Add(link);
                _dbContext.TaskActivities.Add(new TaskActivity
                {
                    ProjectTaskId = task.Id,
                    Type = TaskActivityType.FILE_UPLOADED,
                    ActorId = userId,
                    CreatedAt = now,
                    TaskFile = link,
                    FileName = fileName,
                });
            }
            await _dbContext.SaveChangesAsync(ct);
        }
        catch
        {
            foreach (var key in written)
                storage.Delete(key);
            throw;
        }

        var ids = links.Select(l => l.Id).ToList();
        return await FileDtos(task.Id, userId, ids).ToListAsync(ct);
    }

    /// <summary>Opens a file of a visible task (404 otherwise).</summary>
    public async Task<TicketManager.FileContent> OpenFileAsync(
        string projectCode, string taskCode, long fileId, long userId, CancellationToken ct = default)
    {
        var task = await FindTaskAsync(projectCode, taskCode, userId, ct);
        var file = await _dbContext.TaskFiles
                       .AsNoTracking()
                       .Where(f => f.Id == fileId && f.ProjectTaskId == task.Id && !f.IsDeleted)
                       .Select(f => f.StoredFile)
                       .FirstOrDefaultAsync(ct)
                   ?? throw NotFoundException.For("File", fileId);
        return new TicketManager.FileContent(storage.OpenRead(file.StorageKey), file.FileName, file.ContentType);
    }

    /// <summary>Removes a file from a task (uploader only; FILE_DELETED activity).</summary>
    public async Task DeleteFileAsync(
        string projectCode, string taskCode, long fileId, long userId, CancellationToken ct = default)
    {
        var task = await FindTaskAsync(projectCode, taskCode, userId, ct);
        var link = await _dbContext.TaskFiles
                       .Include(f => f.StoredFile)
                       .FirstOrDefaultAsync(f => f.Id == fileId && f.ProjectTaskId == task.Id && !f.IsDeleted, ct)
                   ?? throw NotFoundException.For("File", fileId);
        if (link.CreatedById != userId)
            throw new ForbiddenException("Only the person who uploaded a file can remove it.");

        var now = DateTime.UtcNow;
        link.IsDeleted = true;
        link.DeletedAt = now;
        link.DeletedById = userId;
        _dbContext.TaskActivities.Add(new TaskActivity
        {
            ProjectTaskId = task.Id,
            Type = TaskActivityType.FILE_DELETED,
            ActorId = userId,
            CreatedAt = now,
            TaskFileId = link.Id,
            FileName = link.StoredFile.FileName,
        });
        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Live files of a task (or only <paramref name="onlyIds"/>), newest first. <c>Id</c> is the
    /// task file link's id.
    /// </summary>
    private IQueryable<TaskFileDto> FileDtos(long taskId, long userId, List<long>? onlyIds)
        => _dbContext.TaskFiles
            .AsNoTracking()
            .Where(f => f.ProjectTaskId == taskId && !f.IsDeleted && (onlyIds == null || onlyIds.Contains(f.Id)))
            .OrderByDescending(f => f.CreatedAt).ThenByDescending(f => f.Id)
            .Join(_dbContext.Users, f => f.CreatedById, u => u.Id, (f, u) => new TaskFileDto(
                f.Id,
                f.StoredFile.FileName,
                f.StoredFile.ContentType,
                f.StoredFile.Size,
                new UserRefDto(u.Id, u.DisplayName, u.AvatarUrl),
                f.CreatedAt,
                f.CreatedById == userId));
}
