using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Managers;

/// <summary>
/// Projects of the customers. Every member of a project's customer sees and manages it
/// (create, update, delete); nobody else does, ADMIN included. Deletion is a soft delete.
/// </summary>
public class ProjectManager(ToriiDbContext db, ProjectCategoryManager categories) : ToriManager(db)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    /// <summary>
    /// Visibility rule, to reuse for every project access: a live project is visible if the
    /// user is a member of its (live) customer and that customer has the Projects feature enabled.
    /// </summary>
    public IQueryable<Project> QueryVisibleTo(long userId) =>
        _dbContext.Projects.Where(p =>
            !p.IsDeleted && !p.Customer.IsDeleted && p.Customer.ProjectsEnabled
            && p.Customer.Members.Any(u => u.Id == userId));

    /// <summary>Live customers of the user that have the Projects feature enabled.</summary>
    private IQueryable<Customer> ProjectCustomersOf(long userId) =>
        _dbContext.Customers.Where(c =>
            !c.IsDeleted && c.ProjectsEnabled && c.Members.Any(u => u.Id == userId));

    /// <summary>Whether the Projects feature is enabled for at least one of the user's customers.</summary>
    public Task<bool> IsEnabledForAsync(long userId, CancellationToken ct = default)
        => ProjectCustomersOf(userId).AnyAsync(ct);

    /// <summary>One page of the projects visible to the user (newest first by default).</summary>
    public async Task<PagedResult<ProjectDto>> ListVisibleAsync(
        long userId, ProjectListQuery query, CancellationToken ct = default)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var projects = QueryVisibleTo(userId).AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = $"%{EscapeLike(query.Search.Trim())}%";
            projects = projects.Where(p => EF.Functions.ILike(p.Code, pattern, "\\")
                                        || EF.Functions.ILike(p.Name, pattern, "\\"));
        }
        if (query.CategoryIds is { } categoryIds)
        {
            var wantedCategories = categoryIds.Distinct().ToList();
            projects = projects.Where(p => wantedCategories.Contains(p.CategoryId));
        }
        if (query.CustomerIds is { } customerIds)
        {
            var wantedCustomers = customerIds.Distinct().ToList();
            projects = projects.Where(p => wantedCustomers.Contains(p.CustomerId));
        }

        var total = await projects.CountAsync(ct);
        var items = total == 0
            ? []
            : await Sort(projects, query.Sort, query.Direction)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(ToDto)
                .ToListAsync(ct);

        return new PagedResult<ProjectDto>(items, page, pageSize, total);
    }

    /// <summary>
    /// Orders the list by <paramref name="field"/>, ties broken newest first (then by id)
    /// so that paging is stable.
    /// </summary>
    private static IOrderedQueryable<Project> Sort(IQueryable<Project> projects, ProjectSortField field, SortDirection direction)
    {
        var asc = direction == SortDirection.ASC;
        IOrderedQueryable<Project> sorted = field switch
        {
            ProjectSortField.CODE => asc ? projects.OrderBy(p => p.Code) : projects.OrderByDescending(p => p.Code),
            ProjectSortField.NAME => asc ? projects.OrderBy(p => p.Name) : projects.OrderByDescending(p => p.Name),
            ProjectSortField.CATEGORY => asc
                ? projects.OrderBy(p => p.Category.Name)
                : projects.OrderByDescending(p => p.Category.Name),
            ProjectSortField.CUSTOMER => asc
                ? projects.OrderBy(p => p.Customer.Name)
                : projects.OrderByDescending(p => p.Customer.Name),
            ProjectSortField.CREATED_BY => asc
                ? projects.OrderBy(p => p.CreatedBy.DisplayName)
                : projects.OrderByDescending(p => p.CreatedBy.DisplayName),
            _ => asc ? projects.OrderBy(p => p.CreatedAt) : projects.OrderByDescending(p => p.CreatedAt),
        };
        return field == ProjectSortField.CREATED_AT
            ? (asc ? sorted.ThenBy(p => p.Id) : sorted.ThenByDescending(p => p.Id))
            : sorted.ThenByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id);
    }

    /// <summary>Project details (404 when the user is not a member of its customer).</summary>
    public async Task<ProjectDto> GetAsync(string code, long userId, CancellationToken ct = default)
        => await QueryVisibleTo(userId)
               .AsNoTracking()
               .Where(p => p.Code == code)
               .Select(ToDto)
               .FirstOrDefaultAsync(ct)
           ?? throw NotFoundException.For("Project", code);

    /// <summary>Ids of a project visible to the user, to scope its tasks (404 otherwise).</summary>
    public sealed record ProjectScope(long Id, long CustomerId);

    /// <summary>The project <paramref name="code"/> when it is visible to the user (404 otherwise).</summary>
    public async Task<ProjectScope> GetScopeAsync(string code, long userId, CancellationToken ct = default)
        => await QueryVisibleTo(userId)
               .Where(p => p.Code == code)
               .Select(p => new ProjectScope(p.Id, p.CustomerId))
               .FirstOrDefaultAsync(ct)
           ?? throw NotFoundException.For("Project", code);

    /// <summary>The user's customers and the live categories, for the project form.</summary>
    public async Task<ProjectOptionsDto> GetOptionsAsync(long userId, CancellationToken ct = default)
    {
        var customers = await ProjectCustomersOf(userId)
            .AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new CustomerRefDto(c.Id, c.Name))
            .ToListAsync(ct);

        return new ProjectOptionsDto(customers, await categories.ListRefsAsync(ct));
    }

    /// <summary>Creates a project for one of the user's customers (403 otherwise).</summary>
    public async Task<ProjectDto> CreateAsync(CreateProjectRequest request, long userId, CancellationToken ct = default)
    {
        var name = NormalizeName(request.Name);

        var isMember = await ProjectCustomersOf(userId).AnyAsync(c => c.Id == request.CustomerId, ct);
        if (!isMember)
            throw new ForbiddenException("You can only create projects for your own customers with projects enabled.");
        await EnsureCategoryAsync(request.CategoryId, ct);

        var project = new Project
        {
            Name = name,
            CategoryId = request.CategoryId,
            CustomerId = request.CustomerId,
            CreatedById = userId,
            UpdatedAt = null,
            TaskCategories = TaskCategory.DefaultNames
                .Select(n => new TaskCategory { Name = n, CreatedById = userId, UpdatedAt = null })
                .ToList(),
        };
        _dbContext.Projects.Add(project);
        // The project code is generated by PostgreSQL and read back here.
        await _dbContext.SaveChangesAsync(ct);

        return await GetAsync(project.Code, userId, ct);
    }

    public async Task<ProjectDto> UpdateAsync(string code, UpdateProjectRequest request, long userId, CancellationToken ct = default)
    {
        var project = await FindTrackedAsync(code, userId, ct);
        var name = NormalizeName(request.Name);
        if (project.CategoryId != request.CategoryId)
            await EnsureCategoryAsync(request.CategoryId, ct);

        project.Name = name;
        project.CategoryId = request.CategoryId;
        project.UpdatedAt = DateTime.UtcNow;
        project.UpdatedById = userId;
        await _dbContext.SaveChangesAsync(ct);

        return await GetAsync(code, userId, ct);
    }

    public async Task DeleteAsync(string code, long userId, CancellationToken ct = default)
    {
        var project = await FindTrackedAsync(code, userId, ct);
        project.IsDeleted = true;
        project.DeletedAt = DateTime.UtcNow;
        project.DeletedById = userId;
        await _dbContext.SaveChangesAsync(ct);
    }

    private async Task EnsureCategoryAsync(long categoryId, CancellationToken ct)
    {
        if (!await categories.ExistsAsync(categoryId, ct))
            throw NotFoundException.For("Project category", categoryId);
    }

    private async Task<Project> FindTrackedAsync(string code, long userId, CancellationToken ct)
        => await QueryVisibleTo(userId).FirstOrDefaultAsync(p => p.Code == code, ct)
           ?? throw NotFoundException.For("Project", code);

    private static readonly Expression<Func<Project, ProjectDto>> ToDto = p => new ProjectDto(
        p.Id,
        p.Code,
        p.Name,
        new ProjectCategoryRefDto(p.CategoryId, p.Category.Name),
        new CustomerRefDto(p.CustomerId, p.Customer.Name),
        new UserRefDto(p.CreatedBy.Id, p.CreatedBy.DisplayName, p.CreatedBy.AvatarUrl),
        p.CreatedAt,
        p.UpdatedAt);

    private static string NormalizeName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length > 0
            ? trimmed
            : throw new ValidationException(
                new Dictionary<string, string[]> { ["name"] = ["Name is required."] });
    }

    /// <summary>Escapes LIKE wildcards typed by the user.</summary>
    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
