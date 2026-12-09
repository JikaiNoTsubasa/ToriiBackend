using Microsoft.EntityFrameworkCore;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Managers;

/// <summary>
/// Time booked on tasks. Only a current responsible books time on a task; the author of an
/// entry edits / deletes it, even after leaving the task. Booking over the estimate is allowed:
/// the response tells it (<see cref="TaskProgressDto.OverBudget"/>).
/// </summary>
public partial class TaskManager
{
    /// <summary>Entries of a task, newest work date first.</summary>
    public async Task<IReadOnlyList<TimeEntryDto>> ListTimeEntriesAsync(
        string projectCode, string taskCode, long userId, CancellationToken ct = default)
    {
        var task = await FindTaskAsync(projectCode, taskCode, userId, ct);
        return await _dbContext.TimeEntries
            .AsNoTracking()
            .Where(e => e.ProjectTaskId == task.Id && !e.IsDeleted)
            .OrderByDescending(e => e.WorkDate).ThenByDescending(e => e.Id)
            .Select(e => new TimeEntryDto(
                e.Id,
                new UserRefDto(e.User.Id, e.User.DisplayName, e.User.AvatarUrl),
                e.WorkDate,
                e.Minutes,
                e.Comment,
                e.CreatedAt,
                e.UserId == userId))
            .ToListAsync(ct);
    }

    /// <summary>Books time on a task (403 when the user is not one of its responsibles).</summary>
    public async Task<TimeBookingResultDto> BookTimeAsync(
        string projectCode, string taskCode, TimeEntryRequest request, long userId, CancellationToken ct = default)
    {
        var task = await FindTaskAsync(projectCode, taskCode, userId, ct);
        if (!await _dbContext.ProjectTaskResponsibles.AnyAsync(r => r.ProjectTaskId == task.Id && r.UserId == userId, ct))
            throw new ForbiddenException("Only the task's responsibles can book time on it.");
        ValidateWorkDate(request.WorkDate);

        var entry = new TimeEntry
        {
            ProjectTaskId = task.Id,
            UserId = userId,
            WorkDate = request.WorkDate,
            Minutes = request.Minutes,
            Comment = NormalizeComment(request.Comment),
            CreatedById = userId,
            UpdatedAt = null,
        };
        _dbContext.TimeEntries.Add(entry);
        await _dbContext.SaveChangesAsync(ct);

        return await BookingResultAsync(task, entry.Id, userId, ct);
    }

    /// <summary>Updates one's own entry (403 for someone else's).</summary>
    public async Task<TimeBookingResultDto> UpdateTimeEntryAsync(
        string projectCode, string taskCode, long entryId, TimeEntryRequest request, long userId, CancellationToken ct = default)
    {
        var task = await FindTaskAsync(projectCode, taskCode, userId, ct);
        var entry = await FindOwnEntryAsync(task.Id, entryId, userId, ct);
        ValidateWorkDate(request.WorkDate);

        entry.WorkDate = request.WorkDate;
        entry.Minutes = request.Minutes;
        entry.Comment = NormalizeComment(request.Comment);
        entry.UpdatedAt = DateTime.UtcNow;
        entry.UpdatedById = userId;
        await _dbContext.SaveChangesAsync(ct);

        return await BookingResultAsync(task, entry.Id, userId, ct);
    }

    /// <summary>Deletes one's own entry (soft delete; 403 for someone else's).</summary>
    public async Task<TaskProgressDto> DeleteTimeEntryAsync(
        string projectCode, string taskCode, long entryId, long userId, CancellationToken ct = default)
    {
        var task = await FindTaskAsync(projectCode, taskCode, userId, ct);
        var entry = await FindOwnEntryAsync(task.Id, entryId, userId, ct);

        entry.IsDeleted = true;
        entry.DeletedAt = DateTime.UtcNow;
        entry.DeletedById = userId;
        await _dbContext.SaveChangesAsync(ct);

        return (await LoadTreeAsync(task.ProjectId, ct)).Progress(task.Id);
    }

    private async Task<TimeBookingResultDto> BookingResultAsync(TaskScope task, long entryId, long userId, CancellationToken ct)
    {
        var entry = await _dbContext.TimeEntries
            .AsNoTracking()
            .Where(e => e.Id == entryId)
            .Select(e => new TimeEntryDto(
                e.Id,
                new UserRefDto(e.User.Id, e.User.DisplayName, e.User.AvatarUrl),
                e.WorkDate,
                e.Minutes,
                e.Comment,
                e.CreatedAt,
                e.UserId == userId))
            .FirstAsync(ct);
        return new TimeBookingResultDto(entry, (await LoadTreeAsync(task.ProjectId, ct)).Progress(task.Id));
    }

    private async Task<TimeEntry> FindOwnEntryAsync(long taskId, long entryId, long userId, CancellationToken ct)
    {
        var entry = await _dbContext.TimeEntries
                        .FirstOrDefaultAsync(e => e.Id == entryId && e.ProjectTaskId == taskId && !e.IsDeleted, ct)
                    ?? throw NotFoundException.For("Time entry", entryId);
        return entry.UserId == userId
            ? entry
            : throw new ForbiddenException("You can only change your own time entries.");
    }

    /// <summary>
    /// No work date in the future. "Today" is taken one day ahead of UTC, so users east of UTC
    /// can book their current day.
    /// </summary>
    private static void ValidateWorkDate(DateOnly workDate)
    {
        if (workDate > DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1))
            throw new ValidationException(
                new Dictionary<string, string[]> { ["workDate"] = ["The work date cannot be in the future."] });
    }

    private static string? NormalizeComment(string? comment)
        => string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
}
