using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Managers;

/// <summary>
/// Projects of the tenant context (tenant-filtered by EF), optionally linked to one customer of
/// the tenant (R31). Every staff member sees them and works on their tasks; creating, editing and
/// deleting them needs PROJECT_MANAGER (checked by the controller, R32). Portal users never see
/// them. Deletion is a soft delete.
/// </summary>
public class ProjectManager(ToriiDbContext db, ITenantContext tenant, ProjectCategoryManager categories) : ToriManager(db)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    /// <summary>
    /// Visibility rule (R31), to reuse for every project access: live projects of the tenant,
    /// for its staff members (and super admins) while PROJECTS is enabled; nothing otherwise.
    /// </summary>
    public IQueryable<Project> QueryVisible()
    {
        var allowed = tenant.HasFeature(Feature.PROJECTS) && (tenant.IsStaff || tenant.IsSuperAdmin);
        return _dbContext.Projects.Where(p => allowed && !p.IsDeleted);
    }

    /// <summary>Live customers of the tenant, to link a project to.</summary>
    private IQueryable<Customer> Customers => _dbContext.Customers.Where(c => c.TenantId == tenant.TenantId && !c.IsDeleted);

    /// <summary>One page of the projects visible to the user (newest first by default).</summary>
    public async Task<PagedResult<ProjectDto>> ListVisibleAsync(ProjectListQuery query, CancellationToken ct = default)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var projects = QueryVisible().AsNoTracking();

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
            projects = projects.Where(p => p.CustomerId != null && wantedCustomers.Contains(p.CustomerId.Value));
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
                ? projects.OrderBy(p => p.Customer == null ? null : p.Customer.Name)
                : projects.OrderByDescending(p => p.Customer == null ? null : p.Customer.Name),
            ProjectSortField.CREATED_BY => asc
                ? projects.OrderBy(p => p.CreatedBy.DisplayName)
                : projects.OrderByDescending(p => p.CreatedBy.DisplayName),
            _ => asc ? projects.OrderBy(p => p.CreatedAt) : projects.OrderByDescending(p => p.CreatedAt),
        };
        return field == ProjectSortField.CREATED_AT
            ? (asc ? sorted.ThenBy(p => p.Id) : sorted.ThenByDescending(p => p.Id))
            : sorted.ThenByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id);
    }

    /// <summary>Project details (404 when not visible).</summary>
    public async Task<ProjectDto> GetAsync(string code, CancellationToken ct = default)
        => await QueryVisible()
               .AsNoTracking()
               .Where(p => p.Code == code)
               .Select(ToDto)
               .FirstOrDefaultAsync(ct)
           ?? throw NotFoundException.For("Project", code);

    /// <summary>Id of a visible project, to scope its tasks (404 otherwise).</summary>
    public sealed record ProjectScope(long Id);

    /// <summary>The project <paramref name="code"/> when it is visible (404 otherwise).</summary>
    public async Task<ProjectScope> GetScopeAsync(string code, CancellationToken ct = default)
        => await QueryVisible()
               .Where(p => p.Code == code)
               .Select(p => new ProjectScope(p.Id))
               .FirstOrDefaultAsync(ct)
           ?? throw NotFoundException.For("Project", code);

    /// <summary>The tenant's customers and live categories, for the project form.</summary>
    public async Task<ProjectOptionsDto> GetOptionsAsync(CancellationToken ct = default)
    {
        var customers = await Customers
            .AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new CustomerRefDto(c.Id, c.Name))
            .ToListAsync(ct);

        return new ProjectOptionsDto(customers, await categories.ListRefsAsync(ct));
    }

    /// <summary>Creates a project of the tenant, optionally for one of its customers (400 otherwise).</summary>
    public async Task<ProjectDto> CreateAsync(CreateProjectRequest request, long userId, CancellationToken ct = default)
    {
        var name = NormalizeName(request.Name);
        await EnsureCustomerAsync(request.CustomerId, ct);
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
        // The project code is generated by PostgreSQL (per-tenant trigger) and read back here.
        await _dbContext.SaveChangesAsync(ct);

        return await GetAsync(project.Code, ct);
    }

    /// <summary>Renames the project, changes its category and its customer (null = none).</summary>
    public async Task<ProjectDto> UpdateAsync(string code, UpdateProjectRequest request, long userId, CancellationToken ct = default)
    {
        var project = await FindTrackedAsync(code, ct);
        var name = NormalizeName(request.Name);
        if (project.CategoryId != request.CategoryId)
            await EnsureCategoryAsync(request.CategoryId, ct);
        if (project.CustomerId != request.CustomerId)
            await EnsureCustomerAsync(request.CustomerId, ct);

        project.Name = name;
        project.CategoryId = request.CategoryId;
        project.CustomerId = request.CustomerId;
        project.UpdatedAt = DateTime.UtcNow;
        project.UpdatedById = userId;
        await _dbContext.SaveChangesAsync(ct);

        return await GetAsync(code, ct);
    }

    public async Task DeleteAsync(string code, long userId, CancellationToken ct = default)
    {
        var project = await FindTrackedAsync(code, ct);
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

    /// <summary>A linked customer must be a live customer of the tenant (400 otherwise).</summary>
    private async Task EnsureCustomerAsync(long? customerId, CancellationToken ct)
    {
        if (customerId is { } id && !await Customers.AnyAsync(c => c.Id == id, ct))
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["customerId"] = ["Unknown customer of this organization."],
            });
    }

    private async Task<Project> FindTrackedAsync(string code, CancellationToken ct)
        => await QueryVisible().FirstOrDefaultAsync(p => p.Code == code, ct)
           ?? throw NotFoundException.For("Project", code);

    private static readonly Expression<Func<Project, ProjectDto>> ToDto = p => new ProjectDto(
        p.Id,
        p.Code,
        p.Name,
        new ProjectCategoryRefDto(p.CategoryId, p.Category.Name),
        p.Customer == null ? null : new CustomerRefDto(p.Customer.Id, p.Customer.Name),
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
