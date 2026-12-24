using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;

namespace Torii.Api.Controllers.Admin;

/// <summary>Global project categories, chosen by users when they create a project.</summary>
[Authorize(Roles = PlatformRoles.SuperAdmin)]
[Route("api/admin/project-categories")]
public class AdminProjectCategoryController(ProjectCategoryManager categories) : ToriController
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ProjectCategoryDto>>> List(CancellationToken ct)
        => Ok(await categories.ListAsync(ct));

    [HttpPost]
    public async Task<ActionResult<ProjectCategoryDto>> Create(ProjectCategoryUpsertRequest request, CancellationToken ct)
        => Ok(await categories.CreateAsync(request, CurrentUserId, ct));

    [HttpPut("{id:long}")]
    public async Task<ActionResult<ProjectCategoryDto>> Rename(long id, ProjectCategoryUpsertRequest request, CancellationToken ct)
        => Ok(await categories.RenameAsync(id, request, CurrentUserId, ct));

    /// <summary>Deletes the category (409 while live projects still use it).</summary>
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await categories.DeleteAsync(id, CurrentUserId, ct);
        return NoContent();
    }
}
