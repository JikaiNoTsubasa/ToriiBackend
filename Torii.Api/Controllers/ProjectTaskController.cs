using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Controllers;

/// <summary>
/// Tasks of a project (tree, time, discussion, files, history). Every user who sees the project
/// manages its tasks; a project or task out of reach answers 404.
/// </summary>
[Authorize]
[RequireStaff]
[RequireFeature(Feature.PROJECTS)]
[Route("api/t/{tenant}/projects/{projectCode}")]
public class ProjectTaskController(TaskManager tasks) : ToriController
{
    /// <summary>Maximum size of one upload request (all files together).</summary>
    private const long MaxUploadRequestBytes = 100L * 1024 * 1024;

    /// <summary>Users who can be made responsible of the project's tasks.</summary>
    [HttpGet("members")]
    public async Task<ActionResult<IReadOnlyList<UserRefDto>>> Members(string projectCode, CancellationToken ct)
        => Ok(await tasks.ListMembersAsync(projectCode, CurrentUserId, ct));

    /// <summary>Every live task of the project, flat (the client builds the tree).</summary>
    [HttpGet("tasks")]
    public async Task<ActionResult<IReadOnlyList<TaskListItemDto>>> List(string projectCode, CancellationToken ct)
        => Ok(await tasks.ListAsync(projectCode, CurrentUserId, ct));

    [HttpGet("tasks/{taskCode}")]
    public async Task<ActionResult<TaskDetailsDto>> Get(string projectCode, string taskCode, CancellationToken ct)
        => Ok(await tasks.GetAsync(projectCode, taskCode, CurrentUserId, ct));

    /// <summary>Creates a task (409 when its estimate exceeds the parent's remaining budget).</summary>
    [HttpPost("tasks")]
    public async Task<ActionResult<TaskDetailsDto>> Create(string projectCode, CreateTaskRequest request, CancellationToken ct)
    {
        var created = await tasks.CreateAsync(projectCode, request, CurrentUserId, ct);
        return CreatedAtAction(nameof(Get), new { tenant = CurrentTenant.Slug, projectCode, taskCode = created.Code }, created);
    }

    [HttpPut("tasks/{taskCode}")]
    public async Task<ActionResult<TaskDetailsDto>> Update(
        string projectCode, string taskCode, UpdateTaskRequest request, CancellationToken ct)
        => Ok(await tasks.UpdateAsync(projectCode, taskCode, request, CurrentUserId, ct));

    [HttpPut("tasks/{taskCode}/status")]
    public async Task<ActionResult<TaskListItemDto>> UpdateStatus(
        string projectCode, string taskCode, UpdateTaskStatusRequest request, CancellationToken ct)
        => Ok(await tasks.UpdateStatusAsync(projectCode, taskCode, request.Status, CurrentUserId, ct));

    /// <summary>Moves / reorders a task (400 on a cycle, 409 on the parent's budget).</summary>
    [HttpPut("tasks/{taskCode}/move")]
    public async Task<IActionResult> Move(string projectCode, string taskCode, MoveTaskRequest request, CancellationToken ct)
    {
        await tasks.MoveAsync(projectCode, taskCode, request, CurrentUserId, ct);
        return NoContent();
    }

    /// <summary>Deletes a task and its whole subtree.</summary>
    [HttpDelete("tasks/{taskCode}")]
    public async Task<IActionResult> Delete(string projectCode, string taskCode, CancellationToken ct)
    {
        await tasks.DeleteAsync(projectCode, taskCode, CurrentUserId, ct);
        return NoContent();
    }

    /// <summary>
    /// Excel export of the time booked on the project's tasks from <c>from</c> to <c>to</c>
    /// (<c>yyyy-MM-dd</c>, both included).
    /// </summary>
    [HttpGet("time-entries/export")]
    public async Task<IActionResult> ExportTime(
        string projectCode, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
    {
        var export = await tasks.ExportTimeAsync(projectCode, from, to, CurrentUserId, ct);
        await AuditLog.WriteAsync(AuditAction.EXPORTED, nameof(Project), null, projectCode,
            new { from, to, file = export.FileName }, ct: ct);
        return File(export.Content, TaskManager.XlsxContentType, export.FileName);
    }

    [HttpGet("tasks/{taskCode}/time-entries")]
    public async Task<ActionResult<IReadOnlyList<TimeEntryDto>>> TimeEntries(
        string projectCode, string taskCode, CancellationToken ct)
        => Ok(await tasks.ListTimeEntriesAsync(projectCode, taskCode, CurrentUserId, ct));

    /// <summary>Books time (responsibles only, 403 otherwise); over the estimate is allowed.</summary>
    [HttpPost("tasks/{taskCode}/time-entries")]
    public async Task<ActionResult<TimeBookingResultDto>> BookTime(
        string projectCode, string taskCode, TimeEntryRequest request, CancellationToken ct)
        => Ok(await tasks.BookTimeAsync(projectCode, taskCode, request, CurrentUserId, ct));

    [HttpPut("tasks/{taskCode}/time-entries/{id:long}")]
    public async Task<ActionResult<TimeBookingResultDto>> UpdateTimeEntry(
        string projectCode, string taskCode, long id, TimeEntryRequest request, CancellationToken ct)
        => Ok(await tasks.UpdateTimeEntryAsync(projectCode, taskCode, id, request, CurrentUserId, ct));

    /// <summary>Deletes one's own entry; returns the task's new progress.</summary>
    [HttpDelete("tasks/{taskCode}/time-entries/{id:long}")]
    public async Task<ActionResult<TaskProgressDto>> DeleteTimeEntry(
        string projectCode, string taskCode, long id, CancellationToken ct)
        => Ok(await tasks.DeleteTimeEntryAsync(projectCode, taskCode, id, CurrentUserId, ct));

    [HttpGet("tasks/{taskCode}/comments")]
    public async Task<ActionResult<IReadOnlyList<TaskCommentDto>>> Comments(
        string projectCode, string taskCode, CancellationToken ct)
        => Ok(await tasks.ListCommentsAsync(projectCode, taskCode, CurrentUserId, ct));

    [HttpPost("tasks/{taskCode}/comments")]
    public async Task<ActionResult<TaskCommentDto>> AddComment(
        string projectCode, string taskCode, TaskCommentRequest request, CancellationToken ct)
        => Ok(await tasks.AddCommentAsync(projectCode, taskCode, request, CurrentUserId, ct));

    [HttpPut("tasks/{taskCode}/comments/{id:long}")]
    public async Task<ActionResult<TaskCommentDto>> UpdateComment(
        string projectCode, string taskCode, long id, TaskCommentRequest request, CancellationToken ct)
        => Ok(await tasks.UpdateCommentAsync(projectCode, taskCode, id, request, CurrentUserId, ct));

    [HttpDelete("tasks/{taskCode}/comments/{id:long}")]
    public async Task<IActionResult> DeleteComment(string projectCode, string taskCode, long id, CancellationToken ct)
    {
        await tasks.DeleteCommentAsync(projectCode, taskCode, id, CurrentUserId, ct);
        return NoContent();
    }

    /// <summary>History of the task, newest first.</summary>
    [HttpGet("tasks/{taskCode}/activities")]
    public async Task<ActionResult<IReadOnlyList<TaskActivityDto>>> Activities(
        string projectCode, string taskCode, CancellationToken ct)
        => Ok(await tasks.ListActivitiesAsync(projectCode, taskCode, CurrentUserId, ct));

    [HttpGet("tasks/{taskCode}/files")]
    public async Task<ActionResult<IReadOnlyList<TaskFileDto>>> Files(
        string projectCode, string taskCode, CancellationToken ct)
        => Ok(await tasks.ListFilesAsync(projectCode, taskCode, CurrentUserId, ct));

    /// <summary>Uploads files (multipart field <c>files</c>, several allowed).</summary>
    [HttpPost("tasks/{taskCode}/files")]
    [RequestSizeLimit(MaxUploadRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadRequestBytes)]
    public async Task<ActionResult<IReadOnlyList<TaskFileDto>>> UploadFiles(
        string projectCode, string taskCode, [FromForm] List<IFormFile> files, CancellationToken ct)
        => Ok(await tasks.UploadFilesAsync(projectCode, taskCode, files, CurrentUserId, ct));

    /// <summary>Downloads a file, always as an attachment with <c>nosniff</c>.</summary>
    [HttpGet("tasks/{taskCode}/files/{id:long}")]
    public async Task<IActionResult> DownloadFile(string projectCode, string taskCode, long id, CancellationToken ct)
    {
        var file = await tasks.OpenFileAsync(projectCode, taskCode, id, CurrentUserId, ct);
        await AuditLog.WriteAsync(AuditAction.FILE_DOWNLOADED, nameof(TaskFile), id.ToString(), file.FileName,
            new { project = projectCode, task = taskCode }, ct: ct);
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(file.Content, "application/octet-stream", file.FileName);
    }

    /// <summary>Removes a file (uploader only).</summary>
    [HttpDelete("tasks/{taskCode}/files/{id:long}")]
    public async Task<IActionResult> DeleteFile(string projectCode, string taskCode, long id, CancellationToken ct)
    {
        await tasks.DeleteFileAsync(projectCode, taskCode, id, CurrentUserId, ct);
        return NoContent();
    }
}
