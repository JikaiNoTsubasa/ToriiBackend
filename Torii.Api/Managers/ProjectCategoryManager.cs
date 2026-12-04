using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Managers;

/// <summary>
/// Administration of the global project categories. Deletion is a soft delete, refused while
/// a live project still uses the category.
/// </summary>
public class ProjectCategoryManager(ToriiDbContext db) : ToriManager(db)
{
    private IQueryable<ProjectCategory> Active => _dbContext.ProjectCategories.Where(c => !c.IsDeleted);

    public async Task<IReadOnlyList<ProjectCategoryDto>> ListAsync(CancellationToken ct = default)
        => await Active
            .AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new ProjectCategoryDto(
                c.Id, c.Name, c.Projects.Count(p => !p.IsDeleted && !p.Customer.IsDeleted), c.CreatedAt, c.UpdatedAt))
            .ToListAsync(ct);

    /// <summary>Live categories, for the project form.</summary>
    public async Task<IReadOnlyList<ProjectCategoryRefDto>> ListRefsAsync(CancellationToken ct = default)
        => await Active
            .AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new ProjectCategoryRefDto(c.Id, c.Name))
            .ToListAsync(ct);

    /// <summary>Whether the category exists and is not deleted.</summary>
    public Task<bool> ExistsAsync(long id, CancellationToken ct = default)
        => Active.AnyAsync(c => c.Id == id, ct);

    public async Task<ProjectCategoryDto> CreateAsync(ProjectCategoryUpsertRequest request, long actorId, CancellationToken ct = default)
    {
        var name = NormalizeName(request.Name);
        await EnsureNameFreeAsync(name, excludedId: null, ct);

        var category = new ProjectCategory
        {
            Name = name,
            CreatedById = actorId,
            UpdatedAt = null,
        };
        _dbContext.ProjectCategories.Add(category);
        await _dbContext.SaveChangesAsync(ct);

        return await GetDtoAsync(category.Id, ct);
    }

    public async Task<ProjectCategoryDto> RenameAsync(long id, ProjectCategoryUpsertRequest request, long actorId, CancellationToken ct = default)
    {
        var category = await FindTrackedAsync(id, ct);
        var name = NormalizeName(request.Name);
        await EnsureNameFreeAsync(name, excludedId: id, ct);

        category.Name = name;
        category.UpdatedAt = DateTime.UtcNow;
        category.UpdatedById = actorId;
        await _dbContext.SaveChangesAsync(ct);

        return await GetDtoAsync(id, ct);
    }

    public async Task DeleteAsync(long id, long actorId, CancellationToken ct = default)
    {
        var category = await FindTrackedAsync(id, ct);

        // Projects of a deleted customer are hidden everywhere: they do not block the deletion.
        var inUse = await _dbContext.Projects.AnyAsync(p =>
            p.CategoryId == id && !p.IsDeleted && !p.Customer.IsDeleted, ct);
        if (inUse)
            throw new ConflictException("This category is still used by projects: move them to another category first.");

        category.IsDeleted = true;
        category.DeletedAt = DateTime.UtcNow;
        category.DeletedById = actorId;
        await _dbContext.SaveChangesAsync(ct);
    }

    private async Task EnsureNameFreeAsync(string name, long? excludedId, CancellationToken ct)
    {
        var lowered = name.ToLower();
        var taken = await Active.AnyAsync(c => c.Id != excludedId && c.Name.ToLower() == lowered, ct);
        if (taken)
            throw new ConflictException($"A project category named \"{name}\" already exists.");
    }

    private async Task<ProjectCategory> FindTrackedAsync(long id, CancellationToken ct)
        => await Active.FirstOrDefaultAsync(c => c.Id == id, ct)
           ?? throw NotFoundException.For("Project category", id);

    private async Task<ProjectCategoryDto> GetDtoAsync(long id, CancellationToken ct)
        => await _dbContext.ProjectCategories
            .AsNoTracking()
            .Where(c => c.Id == id)
            .Select(c => new ProjectCategoryDto(
                c.Id, c.Name, c.Projects.Count(p => !p.IsDeleted && !p.Customer.IsDeleted), c.CreatedAt, c.UpdatedAt))
            .FirstAsync(ct);

    private static string NormalizeName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length > 0
            ? trimmed
            : throw new ValidationException(
                new Dictionary<string, string[]> { ["name"] = ["Name is required."] });
    }
}
