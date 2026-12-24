using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Controllers;

/// <summary>Task categories of a project, managed by every user who sees the project.</summary>
[Authorize]
[RequireStaff]
[RequireFeature(Feature.PROJECTS)]
[Route("api/t/{tenant}/projects/{projectCode}/task-categories")]
public class TaskCategoryController(TaskCategoryManager categories) : ToriController
{
    /// <summary>Live categories with their number of live tasks, by name.</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<TaskCategoryDto>>> List(string projectCode, CancellationToken ct)
        => Ok(await categories.ListAsync(projectCode, CurrentUserId, ct));

    /// <summary>Creates a category (409 when the name is taken in the project).</summary>
    [HttpPost]
    public async Task<ActionResult<TaskCategoryDto>> Create(
        string projectCode, TaskCategoryUpsertRequest request, CancellationToken ct)
        => Ok(await categories.CreateAsync(projectCode, request, CurrentUserId, ct));

    [HttpPut("{id:long}")]
    public async Task<ActionResult<TaskCategoryDto>> Rename(
        string projectCode, long id, TaskCategoryUpsertRequest request, CancellationToken ct)
        => Ok(await categories.RenameAsync(projectCode, id, request, CurrentUserId, ct));

    /// <summary>Deletes a category (409 while live tasks use it, or when it is the last one).</summary>
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(string projectCode, long id, CancellationToken ct)
    {
        await categories.DeleteAsync(projectCode, id, CurrentUserId, ct);
        return NoContent();
    }
}
