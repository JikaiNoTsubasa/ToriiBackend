using Microsoft.EntityFrameworkCore;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Managers;

/// <summary>
/// Discussion (comments, notified to the task's responsibles) and activity history of a task.
/// A comment is edited / deleted by its author only; a deleted comment stays listed as a
/// placeholder without content.
/// </summary>
public partial class TaskManager
{
    public const int MaxCommentLength = 20_000;

    /// <summary>Comments of a task, oldest first.</summary>
    public async Task<IReadOnlyList<TaskCommentDto>> ListCommentsAsync(
        string projectCode, string taskCode, long userId, CancellationToken ct = default)
    {
        var task = await FindTaskAsync(projectCode, taskCode, userId, ct);
        return await _dbContext.TaskComments
            .AsNoTracking()
            .Where(c => c.ProjectTaskId == task.Id)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .Select(c => new TaskCommentDto(
                c.Id,
                new UserRefDto(c.Author.Id, c.Author.DisplayName, c.Author.AvatarUrl),
                c.IsDeleted ? null : c.Content,
                c.CreatedAt,
                c.EditedAt,
                c.IsDeleted,
                c.AuthorId == userId))
            .ToListAsync(ct);
    }

    /// <summary>Posts a comment and notifies the task's responsibles but the author.</summary>
    public async Task<TaskCommentDto> AddCommentAsync(
        string projectCode, string taskCode, TaskCommentRequest request, long userId, CancellationToken ct = default)
    {
        var task = await FindTaskAsync(projectCode, taskCode, userId, ct);
        var content = ValidateComment(request.Content);

        var comment = new TaskComment
        {
            ProjectTaskId = task.Id,
            AuthorId = userId,
            Content = content,
            CreatedById = userId,
            UpdatedAt = null,
        };
        _dbContext.TaskComments.Add(comment);
        await _dbContext.SaveChangesAsync(ct);

        await notifications.NotifyTaskCommentAsync(task.Id, comment.Id, userId, ct);
        return await GetCommentAsync(comment.Id, userId, ct);
    }

    public async Task<TaskCommentDto> UpdateCommentAsync(
        string projectCode, string taskCode, long commentId, TaskCommentRequest request, long userId, CancellationToken ct = default)
    {
        var task = await FindTaskAsync(projectCode, taskCode, userId, ct);
        var comment = await FindOwnCommentAsync(task.Id, commentId, userId, ct);
        var content = ValidateComment(request.Content);

        var now = DateTime.UtcNow;
        comment.Content = content;
        comment.EditedAt = now;
        comment.UpdatedAt = now;
        comment.UpdatedById = userId;
        await _dbContext.SaveChangesAsync(ct);

        return await GetCommentAsync(comment.Id, userId, ct);
    }

    public async Task DeleteCommentAsync(
        string projectCode, string taskCode, long commentId, long userId, CancellationToken ct = default)
    {
        var task = await FindTaskAsync(projectCode, taskCode, userId, ct);
        var comment = await FindOwnCommentAsync(task.Id, commentId, userId, ct);

        comment.IsDeleted = true;
        comment.DeletedAt = DateTime.UtcNow;
        comment.DeletedById = userId;
        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>History of a task, newest first, its payload resolved to names.</summary>
    public async Task<IReadOnlyList<TaskActivityDto>> ListActivitiesAsync(
        string projectCode, string taskCode, long userId, CancellationToken ct = default)
    {
        var task = await FindTaskAsync(projectCode, taskCode, userId, ct);
        return await _dbContext.TaskActivities
            .AsNoTracking()
            .Where(a => a.ProjectTaskId == task.Id)
            .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)
            .Select(a => new TaskActivityDto(
                a.Id,
                a.Type,
                new UserRefDto(a.Actor.Id, a.Actor.DisplayName, a.Actor.AvatarUrl),
                a.CreatedAt,
                a.FromStatus,
                a.ToStatus,
                a.FromCategory == null ? null : a.FromCategory.Name,
                a.ToCategory == null ? null : a.ToCategory.Name,
                a.FromMinutes,
                a.ToMinutes,
                a.User == null ? null : new UserRefDto(a.User.Id, a.User.DisplayName, a.User.AvatarUrl),
                a.FromParent == null ? null : new TaskRefDto(a.FromParent.Code, a.FromParent.Title),
                a.ToParent == null ? null : new TaskRefDto(a.ToParent.Code, a.ToParent.Title),
                a.FileName))
            .ToListAsync(ct);
    }

    private Task<TaskCommentDto> GetCommentAsync(long commentId, long userId, CancellationToken ct)
        => _dbContext.TaskComments
            .AsNoTracking()
            .Where(c => c.Id == commentId)
            .Select(c => new TaskCommentDto(
                c.Id,
                new UserRefDto(c.Author.Id, c.Author.DisplayName, c.Author.AvatarUrl),
                c.IsDeleted ? null : c.Content,
                c.CreatedAt,
                c.EditedAt,
                c.IsDeleted,
                c.AuthorId == userId))
            .FirstAsync(ct);

    private async Task<TaskComment> FindOwnCommentAsync(long taskId, long commentId, long userId, CancellationToken ct)
    {
        var comment = await _dbContext.TaskComments
                          .FirstOrDefaultAsync(c => c.Id == commentId && c.ProjectTaskId == taskId && !c.IsDeleted, ct)
                      ?? throw NotFoundException.For("Comment", commentId);
        return comment.AuthorId == userId
            ? comment
            : throw new ForbiddenException("You can only change your own comments.");
    }

    private static string ValidateComment(string content)
        => IsBlankHtml(content)
            ? throw new ValidationException(
                new Dictionary<string, string[]> { ["content"] = ["The comment cannot be empty."] })
            : content;
}
