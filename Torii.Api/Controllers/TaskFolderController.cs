using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Controllers;

/// <summary>Folders organizing the root tasks of a project (list view).</summary>
[Authorize]
[RequireStaff]
[RequireFeature(Feature.PROJECTS)]
[Route("api/t/{tenant}/projects/{projectCode}/task-folders")]
public class TaskFolderController(TaskFolderManager folders) : ToriController
{
    /// <summary>Every live folder, flat (the client builds the tree).</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<TaskFolderDto>>> List(string projectCode, CancellationToken ct)
        => Ok(await folders.ListAsync(projectCode, CurrentUserId, ct));

    [HttpPost]
    public async Task<ActionResult<TaskFolderDto>> Create(string projectCode, CreateTaskFolderRequest request, CancellationToken ct)
        => Ok(await folders.CreateAsync(projectCode, request, CurrentUserId, ct));

    [HttpPut("{id:long}")]
    public async Task<ActionResult<TaskFolderDto>> Rename(
        string projectCode, long id, RenameTaskFolderRequest request, CancellationToken ct)
        => Ok(await folders.RenameAsync(projectCode, id, request, CurrentUserId, ct));

    /// <summary>Moves / reorders a folder (400 when moved into itself or a subfolder).</summary>
    [HttpPut("{id:long}/move")]
    public async Task<IActionResult> Move(string projectCode, long id, MoveTaskFolderRequest request, CancellationToken ct)
    {
        await folders.MoveAsync(projectCode, id, request, CurrentUserId, ct);
        return NoContent();
    }

    /// <summary>Deletes a folder and its subfolders; their tasks go back to "no folder".</summary>
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(string projectCode, long id, CancellationToken ct)
    {
        await folders.DeleteAsync(projectCode, id, CurrentUserId, ct);
        return NoContent();
    }
}
