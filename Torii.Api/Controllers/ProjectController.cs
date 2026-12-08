using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;

namespace Torii.Api.Controllers;

/// <summary>Projects of the signed-in user's customers (every member of the customer manages them).</summary>
[Authorize]
[Route("api/projects")]
public class ProjectController(ProjectManager projects) : ToriController
{
    /// <summary>
    /// One page of the projects visible to the signed-in user, newest first unless <c>sort</c> /
    /// <c>dir</c> say otherwise. <c>search</c> matches the code or the name; <c>categoryId</c> /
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
            CurrentUserId,
            new ProjectListQuery(search, NullIfEmpty(categoryIds), NullIfEmpty(customerIds), page, pageSize, sort, dir),
            ct));

    private static T[]? NullIfEmpty<T>(T[]? values) => values is { Length: > 0 } ? values : null;

    /// <summary>Whether the Projects feature is enabled for the signed-in user (one of their customers has it).</summary>
    [HttpGet("access")]
    public async Task<ActionResult<ProjectAccessDto>> Access(CancellationToken ct)
        => Ok(new ProjectAccessDto(await projects.IsEnabledForAsync(CurrentUserId, ct)));

    /// <summary>Choices of the project form: the user's customers and the categories.</summary>
    [HttpGet("options")]
    public async Task<ActionResult<ProjectOptionsDto>> Options(CancellationToken ct)
        => Ok(await projects.GetOptionsAsync(CurrentUserId, ct));

    /// <summary>Project details (members of its customer only; 404 otherwise).</summary>
    [HttpGet("{code}")]
    public async Task<ActionResult<ProjectDto>> Get(string code, CancellationToken ct)
        => Ok(await projects.GetAsync(code, CurrentUserId, ct));

    /// <summary>Creates a project for one of the user's customers (403 otherwise).</summary>
    [HttpPost]
    public async Task<ActionResult<ProjectDto>> Create(CreateProjectRequest request, CancellationToken ct)
    {
        var created = await projects.CreateAsync(request, CurrentUserId, ct);
        return CreatedAtAction(nameof(Get), new { code = created.Code }, created);
    }

    [HttpPut("{code}")]
    public async Task<ActionResult<ProjectDto>> Update(string code, UpdateProjectRequest request, CancellationToken ct)
        => Ok(await projects.UpdateAsync(code, request, CurrentUserId, ct));

    [HttpDelete("{code}")]
    public async Task<IActionResult> Delete(string code, CancellationToken ct)
    {
        await projects.DeleteAsync(code, CurrentUserId, ct);
        return NoContent();
    }
}
