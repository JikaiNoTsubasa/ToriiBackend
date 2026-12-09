using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Managers;

/// <summary>
/// Task categories of a project, managed by every user who sees the project. Deletion is a soft
/// delete, refused while a live task uses the category or when it is the project's last one.
/// </summary>
public class TaskCategoryManager(ToriiDbContext db, ProjectManager projects) : ToriManager(db)
{
    private IQueryable<TaskCategory> ActiveOf(long projectId)
        => _dbContext.TaskCategories.Where(c => c.ProjectId == projectId && !c.IsDeleted);

    public async Task<IReadOnlyList<TaskCategoryDto>> ListAsync(string projectCode, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        return await ActiveOf(project.Id)
            .AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new TaskCategoryDto(c.Id, c.Name, c.Tasks.Count(t => !t.IsDeleted)))
            .ToListAsync(ct);
    }

    public async Task<TaskCategoryDto> CreateAsync(
        string projectCode, TaskCategoryUpsertRequest request, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var name = NormalizeName(request.Name);
        await EnsureNameFreeAsync(project.Id, name, excludedId: null, ct);

        var category = new TaskCategory
        {
            ProjectId = project.Id,
            Name = name,
            CreatedById = userId,
            UpdatedAt = null,
        };
        _dbContext.TaskCategories.Add(category);
        await _dbContext.SaveChangesAsync(ct);

        return new TaskCategoryDto(category.Id, category.Name, 0);
    }

    public async Task<TaskCategoryDto> RenameAsync(
        string projectCode, long id, TaskCategoryUpsertRequest request, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var category = await FindTrackedAsync(project.Id, id, ct);
        var name = NormalizeName(request.Name);
        await EnsureNameFreeAsync(project.Id, name, excludedId: id, ct);

        category.Name = name;
        category.UpdatedAt = DateTime.UtcNow;
        category.UpdatedById = userId;
        await _dbContext.SaveChangesAsync(ct);

        var taskCount = await _dbContext.ProjectTasks.CountAsync(t => t.CategoryId == id && !t.IsDeleted, ct);
        return new TaskCategoryDto(id, name, taskCount);
    }

    public async Task DeleteAsync(string projectCode, long id, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var category = await FindTrackedAsync(project.Id, id, ct);

        if (await _dbContext.ProjectTasks.AnyAsync(t => t.CategoryId == id && !t.IsDeleted, ct))
            throw new ConflictException("This category is still used by tasks: move them to another category first.");
        if (!await ActiveOf(project.Id).AnyAsync(c => c.Id != id, ct))
            throw new ConflictException("A project needs at least one task category.");

        category.IsDeleted = true;
        category.DeletedAt = DateTime.UtcNow;
        category.DeletedById = userId;
        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>Whether <paramref name="categoryId"/> is a live category of the project.</summary>
    public Task<bool> ExistsAsync(long projectId, long categoryId, CancellationToken ct = default)
        => ActiveOf(projectId).AnyAsync(c => c.Id == categoryId, ct);

    private async Task EnsureNameFreeAsync(long projectId, string name, long? excludedId, CancellationToken ct)
    {
        var lowered = name.ToLower();
        var taken = await ActiveOf(projectId).AnyAsync(c => c.Id != excludedId && c.Name.ToLower() == lowered, ct);
        if (taken)
            throw new ConflictException($"A task category named \"{name}\" already exists in this project.");
    }

    private async Task<TaskCategory> FindTrackedAsync(long projectId, long id, CancellationToken ct)
        => await ActiveOf(projectId).FirstOrDefaultAsync(c => c.Id == id, ct)
           ?? throw NotFoundException.For("Task category", id);

    private static string NormalizeName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length > 0
            ? trimmed
            : throw new ValidationException(
                new Dictionary<string, string[]> { ["name"] = ["Name is required."] });
    }
}
