using System.Linq.Expressions;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;
using Torii.Api.Services;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Managers;

/// <summary>
/// Tasks of the projects: a tree per project (unlimited depth), with categories, statuses,
/// estimates, responsibles, booked time, a discussion, files and an activity history.
/// Access follows the project's visibility (<see cref="ProjectManager.QueryVisibleTo"/>): every
/// user who sees the project manages its tasks; only responsibles book time.
/// Budget rule: when a task has an estimate, the estimates of its direct live children must not
/// add up to more than it (<see cref="TaskBudgetException"/>).
/// </summary>
public partial class TaskManager(
    ToriiDbContext db,
    ProjectManager projects,
    TaskCategoryManager categories,
    TaskFolderManager folders,
    TicketManager tickets,
    ITenantContext tenant,
    IFileStorage storage,
    IOptions<FileStorageOptions> storageOptions,
    NotificationManager notifications) : ToriManager(db)
{
    /// <summary>A visible task, resolved from its project and task codes.</summary>
    private sealed record TaskScope(long ProjectId, long CustomerId, long Id);

    private IQueryable<ProjectTask> LiveOf(long projectId)
        => _dbContext.ProjectTasks.Where(t => t.ProjectId == projectId && !t.IsDeleted);

    /// <summary>Users who can be made responsible: active members of the project's customer.</summary>
    private IQueryable<User> AssignableUsers(long customerId)
        => _dbContext.Users.Where(u =>
            u.IsActive && !u.IsDeleted && u.Status == AccountStatus.ACTIVE
            && u.Parties.Any(p => p.Id == customerId));

    /// <summary>Assignable users of the project, by name.</summary>
    public async Task<IReadOnlyList<UserRefDto>> ListMembersAsync(string projectCode, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        return await AssignableUsers(project.CustomerId)
            .AsNoTracking()
            .OrderBy(u => u.DisplayName)
            .Select(u => new UserRefDto(u.Id, u.DisplayName, u.AvatarUrl))
            .ToListAsync(ct);
    }

    /// <summary>Every live task of the project, flat, ordered by parent then position.</summary>
    public async Task<IReadOnlyList<TaskListItemDto>> ListAsync(string projectCode, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        return await ListItemsAsync(project.Id, taskCode: null, ct);
    }

    public async Task<TaskDetailsDto> GetAsync(string projectCode, string taskCode, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        return await GetDetailsAsync(project.Id, taskCode, userId, ct);
    }

    public async Task<TaskDetailsDto> CreateAsync(
        string projectCode, CreateTaskRequest request, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var title = NormalizeTitle(request.Title);
        var description = NormalizeDescription(request.Description);
        await EnsureCategoryAsync(project.Id, request.CategoryId, ct);
        var responsibleIds = await ValidateResponsiblesAsync(project.CustomerId, request.ResponsibleIds, new HashSet<long>(), ct);

        long? parentId = null;
        long? folderId = null;
        var ticketNumber = string.IsNullOrWhiteSpace(request.TicketNumber) ? null : request.TicketNumber.Trim();
        long? ticketId = null;
        if (string.IsNullOrWhiteSpace(request.ParentCode))
        {
            folderId = request.FolderId;
            if (folderId is { } id)
                await folders.EnsureExistsAsync(project.Id, id, ct);
            if (ticketNumber is not null)
                ticketId = await EnsureTicketLinkableAsync(ticketNumber, project.CustomerId, ct);
        }
        else if (ticketNumber is not null)
        {
            throw new ValidationException("Only a top-level task can be linked to a ticket.");
        }
        else
        {
            var parent = await LiveOf(project.Id)
                             .Where(t => t.Code == request.ParentCode)
                             .Select(t => new { t.Id, t.EstimatedMinutes })
                             .FirstOrDefaultAsync(ct)
                         ?? throw NotFoundException.For("Task", request.ParentCode);
            parentId = parent.Id;
            if (parent.EstimatedMinutes is { } budget && request.EstimatedMinutes is { } estimate)
                await EnsureFitsParentAsync(parent.Id, budget, estimate, excludedId: null, ct);
        }

        var now = DateTime.UtcNow;
        var task = new ProjectTask
        {
            ProjectId = project.Id,
            ParentId = parentId,
            FolderId = folderId,
            TicketId = ticketId,
            Position = await SiblingsOf(project.Id, parentId, folderId).CountAsync(ct),
            Title = title,
            Description = description,
            Status = request.Status,
            CategoryId = request.CategoryId,
            EstimatedMinutes = request.EstimatedMinutes,
            CreatedAt = now,
            CreatedById = userId,
            UpdatedAt = null,
            Responsibles = responsibleIds
                .Select(id => new ProjectTaskResponsible { UserId = id, AssignedAt = now, AssignedById = userId })
                .ToList(),
        };
        task.Activities.Add(new TaskActivity { Type = TaskActivityType.CREATED, ActorId = userId, CreatedAt = now });
        _dbContext.ProjectTasks.Add(task);
        // The task code is generated by PostgreSQL and read back here.
        await _dbContext.SaveChangesAsync(ct);

        await notifications.NotifyTaskAssignedAsync(task.Id, responsibleIds.Where(id => id != userId), userId, ct);
        return await GetDetailsAsync(project.Id, task.Code, userId, ct);
    }

    /// <summary>
    /// Updates a task: each change of status, category, estimate and responsibles is recorded in
    /// its history; new responsibles (other than the actor) are notified.
    /// </summary>
    public async Task<TaskDetailsDto> UpdateAsync(
        string projectCode, string taskCode, UpdateTaskRequest request, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var task = await LiveOf(project.Id)
                       .Include(t => t.Responsibles)
                       .FirstOrDefaultAsync(t => t.Code == taskCode, ct)
                   ?? throw NotFoundException.For("Task", taskCode);

        var title = NormalizeTitle(request.Title);
        var description = NormalizeDescription(request.Description);
        if (task.CategoryId != request.CategoryId)
            await EnsureCategoryAsync(project.Id, request.CategoryId, ct);
        var current = task.Responsibles.Select(r => r.UserId).ToHashSet();
        var responsibleIds = await ValidateResponsiblesAsync(project.CustomerId, request.ResponsibleIds, current, ct);
        if (request.EstimatedMinutes != task.EstimatedMinutes && request.EstimatedMinutes is { } estimate)
            await EnsureEstimateAllowedAsync(task, estimate, ct);
        var changesFolder = task.ParentId == null && task.FolderId != request.FolderId;
        if (changesFolder && request.FolderId is { } folderId)
            await folders.EnsureExistsAsync(project.Id, folderId, ct);

        var now = DateTime.UtcNow;
        if (changesFolder)
        {
            // Last in the new folder; the old folder's tasks close the gap.
            Renumber(await SiblingsAsync(project.Id, null, task.FolderId, task.Id, ct));
            task.Position = await SiblingsOf(project.Id, null, request.FolderId).CountAsync(ct);
            task.FolderId = request.FolderId;
        }
        SetStatus(task, request.Status, userId, now);
        if (task.CategoryId != request.CategoryId)
        {
            task.Activities.Add(new TaskActivity
            {
                Type = TaskActivityType.CATEGORY_CHANGED,
                ActorId = userId,
                CreatedAt = now,
                FromCategoryId = task.CategoryId,
                ToCategoryId = request.CategoryId,
            });
            task.CategoryId = request.CategoryId;
        }
        if (task.EstimatedMinutes != request.EstimatedMinutes)
        {
            task.Activities.Add(new TaskActivity
            {
                Type = TaskActivityType.ESTIMATE_CHANGED,
                ActorId = userId,
                CreatedAt = now,
                FromMinutes = task.EstimatedMinutes,
                ToMinutes = request.EstimatedMinutes,
            });
            task.EstimatedMinutes = request.EstimatedMinutes;
        }

        foreach (var removed in task.Responsibles.Where(r => !responsibleIds.Contains(r.UserId)).ToList())
        {
            _dbContext.ProjectTaskResponsibles.Remove(removed);
            task.Activities.Add(new TaskActivity
            {
                Type = TaskActivityType.RESPONSIBLE_REMOVED, ActorId = userId, CreatedAt = now, UserId = removed.UserId,
            });
        }
        var added = responsibleIds.Where(id => !current.Contains(id)).ToList();
        foreach (var id in added)
        {
            task.Responsibles.Add(new ProjectTaskResponsible { UserId = id, AssignedAt = now, AssignedById = userId });
            task.Activities.Add(new TaskActivity
            {
                Type = TaskActivityType.RESPONSIBLE_ADDED, ActorId = userId, CreatedAt = now, UserId = id,
            });
        }

        task.Title = title;
        task.Description = description;
        task.UpdatedAt = now;
        task.UpdatedById = userId;
        await _dbContext.SaveChangesAsync(ct);

        await notifications.NotifyTaskAssignedAsync(task.Id, added.Where(id => id != userId), userId, ct);
        return await GetDetailsAsync(project.Id, taskCode, userId, ct);
    }

    /// <summary>Changes the status only (board drag-and-drop).</summary>
    public async Task<TaskListItemDto> UpdateStatusAsync(
        string projectCode, string taskCode, ProjectTaskStatus status, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var task = await LiveOf(project.Id).FirstOrDefaultAsync(t => t.Code == taskCode, ct)
                   ?? throw NotFoundException.For("Task", taskCode);

        if (task.Status != status)
        {
            var now = DateTime.UtcNow;
            SetStatus(task, status, userId, now);
            task.UpdatedAt = now;
            task.UpdatedById = userId;
            await _dbContext.SaveChangesAsync(ct);
        }

        return (await ListItemsAsync(project.Id, taskCode, ct)).Single();
    }

    private static void SetStatus(ProjectTask task, ProjectTaskStatus status, long userId, DateTime now)
    {
        if (task.Status == status)
            return;
        task.Activities.Add(new TaskActivity
        {
            Type = TaskActivityType.STATUS_CHANGED,
            ActorId = userId,
            CreatedAt = now,
            FromStatus = task.Status,
            ToStatus = status,
        });
        task.Status = status;
    }

    /// <summary>
    /// Checks a new estimate of <paramref name="task"/> against both sides of the budget rule:
    /// its children must fit in it, and it must fit in its parent's remaining budget.
    /// </summary>
    private async Task EnsureEstimateAllowedAsync(ProjectTask task, int estimate, CancellationToken ct)
    {
        var children = await ChildrenEstimateSumAsync(task.Id, excludedId: null, ct);
        if (children > estimate)
            throw TaskBudgetException.BelowChildren(children);

        if (task.ParentId is { } parentId)
        {
            var parentBudget = await _dbContext.ProjectTasks
                .Where(t => t.Id == parentId)
                .Select(t => t.EstimatedMinutes)
                .FirstAsync(ct);
            if (parentBudget is { } budget)
                await EnsureFitsParentAsync(parentId, budget, estimate, excludedId: task.Id, ct);
        }
    }

    /// <summary>409 when <paramref name="estimate"/> does not fit in what the parent's other children leave.</summary>
    private async Task EnsureFitsParentAsync(long parentId, int budget, int estimate, long? excludedId, CancellationToken ct)
    {
        var used = await ChildrenEstimateSumAsync(parentId, excludedId, ct);
        if (used + estimate > budget)
            throw TaskBudgetException.ParentBudget(Math.Max(0, budget - used));
    }

    /// <summary>Sum of the estimates of the live children of a task (not estimated = 0).</summary>
    private Task<int> ChildrenEstimateSumAsync(long parentId, long? excludedId, CancellationToken ct)
        => _dbContext.ProjectTasks
            .Where(t => t.ParentId == parentId && !t.IsDeleted && t.Id != excludedId)
            .SumAsync(t => t.EstimatedMinutes ?? 0, ct);

    private async Task EnsureCategoryAsync(long projectId, long categoryId, CancellationToken ct)
    {
        if (!await categories.ExistsAsync(projectId, categoryId, ct))
            throw NotFoundException.For("Task category", categoryId);
    }

    /// <summary>
    /// Distinct responsible ids; the ones not already assigned must be assignable (400 otherwise),
    /// so a responsible who left the customer does not block saving the task.
    /// </summary>
    private async Task<List<long>> ValidateResponsiblesAsync(
        long customerId, IReadOnlyList<long>? requested, IReadOnlySet<long> alreadyAssigned, CancellationToken ct)
    {
        var ids = (requested ?? []).Distinct().ToList();
        var toCheck = ids.Where(id => !alreadyAssigned.Contains(id)).ToList();
        if (toCheck.Count > 0 &&
            await AssignableUsers(customerId).CountAsync(u => toCheck.Contains(u.Id), ct) != toCheck.Count)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["responsibleIds"] = ["Responsibles must be active members of the project's customer."],
            });
        return ids;
    }

    /// <summary>The visible task <paramref name="taskCode"/> of the project (404 otherwise).</summary>
    private async Task<TaskScope> FindTaskAsync(string projectCode, string taskCode, long userId, CancellationToken ct)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var id = await LiveOf(project.Id)
                     .Where(t => t.Code == taskCode)
                     .Select(t => (long?)t.Id)
                     .FirstOrDefaultAsync(ct)
                 ?? throw NotFoundException.For("Task", taskCode);
        return new TaskScope(project.Id, project.CustomerId, id);
    }

    /// <summary>List items of the project (or only <paramref name="taskCode"/>), with their time figures.</summary>
    private async Task<IReadOnlyList<TaskListItemDto>> ListItemsAsync(long projectId, string? taskCode, CancellationToken ct)
    {
        var tree = await LoadTreeAsync(projectId, ct);
        var query = LiveOf(projectId).AsNoTracking();
        if (taskCode is not null)
            query = query.Where(t => t.Code == taskCode);

        var rows = await query
            .OrderBy(t => t.ParentId).ThenBy(t => t.Position).ThenBy(t => t.Id)
            .Select(ToRow)
            .ToListAsync(ct);

        return rows.Select(r => new TaskListItemDto(
                r.Id, r.Code, r.ParentId, r.FolderId, r.Position, r.Title, r.Status, r.Category, r.Responsibles,
                r.EstimatedMinutes, tree.Booked(r.Id), tree.RolledUp(r.Id), tree.ChildCount(r.Id),
                r.CommentCount, r.UpdatedAt))
            .ToList();
    }

    private async Task<TaskDetailsDto> GetDetailsAsync(long projectId, string taskCode, long userId, CancellationToken ct)
    {
        var task = await LiveOf(projectId)
                       .AsNoTracking()
                       .Where(t => t.Code == taskCode)
                       .Select(t => new
                       {
                           Row = new TaskRow(
                               t.Id, t.Code, t.ParentId, t.FolderId, t.Position, t.Title, t.Status,
                               new TaskCategoryRefDto(t.CategoryId, t.Category.Name),
                               t.Responsibles
                                   .OrderBy(r => r.User.DisplayName)
                                   .Select(r => new UserRefDto(r.User.Id, r.User.DisplayName, r.User.AvatarUrl))
                                   .ToList(),
                               t.EstimatedMinutes,
                               t.Comments.Count(c => !c.IsDeleted),
                               t.UpdatedAt),
                           t.Description,
                           t.TicketId,
                           CreatedBy = new UserRefDto(t.CreatedBy.Id, t.CreatedBy.DisplayName, t.CreatedBy.AvatarUrl),
                           t.CreatedAt,
                       })
                       .FirstOrDefaultAsync(ct)
                   ?? throw NotFoundException.For("Task", taskCode);

        var tree = await LoadTreeAsync(projectId, ct);
        var r = task.Row;
        var ancestors = tree.AncestorsOf(r.Id).Select(a => new TaskRefDto(a.Code, a.Title)).ToList();
        int? remaining = r.EstimatedMinutes is { } estimate ? estimate - tree.ChildEstimateSum(r.Id) : null;
        var ticket = task.TicketId is { } linkedTicketId ? await VisibleTicketAsync(linkedTicketId, ct) : null;

        return new TaskDetailsDto(
            r.Id, r.Code, r.ParentId, r.FolderId, r.Position, r.Title, task.Description, r.Status, r.Category, r.Responsibles,
            r.EstimatedMinutes, tree.Booked(r.Id), tree.RolledUp(r.Id), tree.ChildCount(r.Id),
            tree.DescendantCount(r.Id), r.CommentCount, remaining,
            ancestors.Count > 0 ? ancestors[^1] : null, ancestors, ticket,
            task.CreatedBy, task.CreatedAt, r.UpdatedAt,
            r.Responsibles.Any(u => u.Id == userId));
    }

    /// <summary>Columns of a task read from the database (time figures come from the tree).</summary>
    private sealed record TaskRow(
        long Id,
        string Code,
        long? ParentId,
        long? FolderId,
        int Position,
        string Title,
        ProjectTaskStatus Status,
        TaskCategoryRefDto Category,
        List<UserRefDto> Responsibles,
        int? EstimatedMinutes,
        int CommentCount,
        DateTime? UpdatedAt);

    private static readonly Expression<Func<ProjectTask, TaskRow>> ToRow = t => new TaskRow(
        t.Id,
        t.Code,
        t.ParentId,
        t.FolderId,
        t.Position,
        t.Title,
        t.Status,
        new TaskCategoryRefDto(t.CategoryId, t.Category.Name),
        t.Responsibles
            .OrderBy(r => r.User.DisplayName)
            .Select(r => new UserRefDto(r.User.Id, r.User.DisplayName, r.User.AvatarUrl))
            .ToList(),
        t.EstimatedMinutes,
        t.Comments.Count(c => !c.IsDeleted),
        t.UpdatedAt);

    private static string NormalizeTitle(string title)
    {
        var trimmed = title.Trim();
        return trimmed.Length > 0
            ? trimmed
            : throw new ValidationException(
                new Dictionary<string, string[]> { ["title"] = ["Title is required."] });
    }

    /// <summary>Description HTML, or null when it is blank (empty editor markup).</summary>
    private static string? NormalizeDescription(string? html)
        => html is null || IsBlankHtml(html) ? null : html;

    private static bool IsBlankHtml(string html)
        => string.IsNullOrWhiteSpace(WebUtility.HtmlDecode(HtmlTag().Replace(html, " ")));

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex HtmlTag();
}
