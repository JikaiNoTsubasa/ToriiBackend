using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Controllers;

/// <summary>
/// Projects of a tenant: seen by its staff members, created / edited / deleted by its project
/// managers (R31, R32). Portal users get 404.
/// </summary>
[Authorize]
[RequireStaff]
[RequireFeature(Feature.PROJECTS)]
[Route("api/t/{tenant}/projects")]
public class ProjectController(ProjectManager projects) : ToriController
{
    /// <summary>
    /// One page of the tenant's projects, newest first unless <c>sort</c> / <c>dir</c> say
    /// otherwise. <c>search</c> matches the code or the name; <c>categoryId</c> /
    /// <c>customerId</c> (repeatable, e.g. <c>?categoryId=1&amp;categoryId=4</c>) keep the projects
    /// of one of them; absent means "any". <c>pageSize</c> is capped at 100.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<PagedResult<ProjectDto>>> List(
        [FromQuery] string? search,
        [FromQuery(Name = "categoryId")] long[]? categoryIds,
        [FromQuery(Name = "customerId")] long[]? customerIds,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = ProjectManager.DefaultPageSize,
        [FromQuery] ProjectSortField sort = ProjectSortField.CREATED_AT,
        [FromQuery] SortDirection dir = SortDirection.DESC,
        CancellationToken ct = default)
        => Ok(await projects.ListVisibleAsync(
            new ProjectListQuery(search, NullIfEmpty(categoryIds), NullIfEmpty(customerIds), page, pageSize, sort, dir),
            ct));

    private static T[]? NullIfEmpty<T>(T[]? values) => values is { Length: > 0 } ? values : null;

    /// <summary>Choices of the project form: the tenant's customers and categories.</summary>
    [HttpGet("options")]
    public async Task<ActionResult<ProjectOptionsDto>> Options(CancellationToken ct)
        => Ok(await projects.GetOptionsAsync(ct));

    [HttpGet("{code}")]
    public async Task<ActionResult<ProjectDto>> Get(string code, CancellationToken ct)
        => Ok(await projects.GetAsync(code, ct));

    /// <summary>Creates a project, optionally for a customer of the tenant (PROJECT_MANAGER).</summary>
    [HttpPost]
    [RequireTenantRole(TenantRole.PROJECT_MANAGER)]
    public async Task<ActionResult<ProjectDto>> Create(CreateProjectRequest request, CancellationToken ct)
    {
        var created = await projects.CreateAsync(request, CurrentUserId, ct);
        return CreatedAtAction(nameof(Get), new { tenant = CurrentTenant.Slug, code = created.Code }, created);
    }

    /// <summary>Renames the project, changes its category and customer (PROJECT_MANAGER).</summary>
    [HttpPut("{code}")]
    [RequireTenantRole(TenantRole.PROJECT_MANAGER)]
    public async Task<ActionResult<ProjectDto>> Update(string code, UpdateProjectRequest request, CancellationToken ct)
        => Ok(await projects.UpdateAsync(code, request, CurrentUserId, ct));

    [HttpDelete("{code}")]
    [RequireTenantRole(TenantRole.PROJECT_MANAGER)]
    public async Task<IActionResult> Delete(string code, CancellationToken ct)
    {
        await projects.DeleteAsync(code, CurrentUserId, ct);
        return NoContent();
    }
}
