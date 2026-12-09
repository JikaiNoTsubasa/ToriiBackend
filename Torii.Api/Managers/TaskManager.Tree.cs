using Microsoft.EntityFrameworkCore;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Managers;

/// <summary>
/// Tree of a project's tasks: rolled-up time figures (computed in memory from two small
/// queries, never stored), moving / reordering, and subtree deletion.
/// </summary>
public partial class TaskManager
{
    /// <summary>Structure of one live task, enough to walk the tree.</summary>
    private sealed record TaskNode(long Id, long? ParentId, long? FolderId, string Code, string Title, int? EstimatedMinutes);

    /// <summary>
    /// Live tasks of a project with their booked time. Projects are expected to stay below a few
    /// thousand tasks, so the whole structure is loaded and aggregated in memory.
    /// </summary>
    private async Task<TaskTree> LoadTreeAsync(long projectId, CancellationToken ct)
    {
        var nodes = await LiveOf(projectId)
            .AsNoTracking()
            .Select(t => new TaskNode(t.Id, t.ParentId, t.FolderId, t.Code, t.Title, t.EstimatedMinutes))
            .ToListAsync(ct);
        var booked = await _dbContext.TimeEntries
            .Where(e => !e.IsDeleted && e.ProjectTask.ProjectId == projectId && !e.ProjectTask.IsDeleted)
            .GroupBy(e => e.ProjectTaskId)
            .Select(g => new { TaskId = g.Key, Minutes = g.Sum(e => e.Minutes) })
            .ToDictionaryAsync(g => g.TaskId, g => g.Minutes, ct);

        return new TaskTree(nodes, booked);
    }

    private sealed class TaskTree
    {
        private readonly Dictionary<long, TaskNode> _nodes;
        private readonly Dictionary<long, List<TaskNode>> _children = [];
        private readonly Dictionary<long, int> _booked;
        private readonly Dictionary<long, int> _rolledUp = [];
        private readonly Dictionary<long, int> _descendants = [];

        public TaskTree(IReadOnlyList<TaskNode> nodes, Dictionary<long, int> booked)
        {
            _nodes = nodes.ToDictionary(n => n.Id);
            _booked = booked;
            foreach (var node in nodes)
            {
                if (node.ParentId is not { } parentId)
                    continue;
                if (!_children.TryGetValue(parentId, out var siblings))
                    _children[parentId] = siblings = [];
                siblings.Add(node);
            }
            foreach (var node in nodes.Where(n => n.ParentId is not { } p || !_nodes.ContainsKey(p)))
                Aggregate(node.Id);
        }

        /// <summary>Post-order walk: rolled-up time and descendant count of a subtree.</summary>
        private (int RolledUp, int Descendants) Aggregate(long id)
        {
            var rolledUp = Booked(id);
            var descendants = 0;
            foreach (var child in ChildrenOf(id))
            {
                var (childRolledUp, childDescendants) = Aggregate(child.Id);
                rolledUp += childRolledUp;
                descendants += childDescendants + 1;
            }
            _rolledUp[id] = rolledUp;
            _descendants[id] = descendants;
            return (rolledUp, descendants);
        }

        public TaskNode? Find(long id) => _nodes.GetValueOrDefault(id);

        public TaskNode? FindByCode(string code) => _nodes.Values.FirstOrDefault(n => n.Code == code);

        public IReadOnlyList<TaskNode> ChildrenOf(long id) => _children.TryGetValue(id, out var c) ? c : [];

        public int Booked(long id) => _booked.GetValueOrDefault(id);

        public int RolledUp(long id) => _rolledUp.GetValueOrDefault(id);

        public int ChildCount(long id) => ChildrenOf(id).Count;

        public int DescendantCount(long id) => _descendants.GetValueOrDefault(id);

        public int ChildEstimateSum(long id) => ChildrenOf(id).Sum(c => c.EstimatedMinutes ?? 0);

        /// <summary>Ids of every descendant of a task (not the task itself).</summary>
        public List<long> DescendantIds(long id)
        {
            var ids = new List<long>();
            var pending = new Stack<long>([id]);
            while (pending.TryPop(out var current))
                foreach (var child in ChildrenOf(current))
                {
                    ids.Add(child.Id);
                    pending.Push(child.Id);
                }
            return ids;
        }

        /// <summary>Path from the root task down to the parent of a task.</summary>
        public List<TaskNode> AncestorsOf(long id)
        {
            var path = new List<TaskNode>();
            var current = Find(id)?.ParentId;
            while (current is { } parentId && Find(parentId) is { } parent && path.Count < _nodes.Count)
            {
                path.Add(parent);
                current = parent.ParentId;
            }
            path.Reverse();
            return path;
        }

        public TaskProgressDto Progress(long id)
        {
            var estimate = Find(id)?.EstimatedMinutes;
            var rolledUp = RolledUp(id);
            return new TaskProgressDto(estimate, Booked(id), rolledUp, estimate is { } e && rolledUp > e);
        }
    }

    /// <summary>
    /// Moves a task under another task of the project, or to the root in a folder (or none), at a
    /// position among its new siblings; old and new siblings are renumbered. 400 when the target
    /// parent does not exist in the project or is the task itself / one of its descendants; 409
    /// when the task's estimate does not fit in the new parent's budget. A subtask leaves its
    /// folder: it follows its parent.
    /// </summary>
    public async Task MoveAsync(
        string projectCode, string taskCode, MoveTaskRequest request, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var task = await LiveOf(project.Id).FirstOrDefaultAsync(t => t.Code == taskCode, ct)
                   ?? throw NotFoundException.For("Task", taskCode);
        var tree = await LoadTreeAsync(project.Id, ct);

        long? newParentId = null;
        if (!string.IsNullOrWhiteSpace(request.ParentCode))
        {
            var parent = tree.FindByCode(request.ParentCode)
                         ?? throw new ValidationException("The target parent task does not exist in this project.");
            if (parent.Id == task.Id || tree.DescendantIds(task.Id).Contains(parent.Id))
                throw new ValidationException("A task cannot be moved under itself or one of its subtasks.");
            if (task.TicketNumber is not null)
                throw new ValidationException("A task linked to a ticket stays a top-level task.");
            newParentId = parent.Id;

            if (newParentId != task.ParentId && parent.EstimatedMinutes is { } budget && task.EstimatedMinutes is { } estimate)
            {
                var used = tree.ChildEstimateSum(parent.Id);
                if (used + estimate > budget)
                    throw TaskBudgetException.ParentBudget(Math.Max(0, budget - used));
            }
        }

        var newFolderId = newParentId is null ? request.FolderId : null;
        if (newFolderId is { } folderId)
            await folders.EnsureExistsAsync(project.Id, folderId, ct);

        var (oldParentId, oldFolderId) = (task.ParentId, task.FolderId);
        var newSiblings = await SiblingsAsync(project.Id, newParentId, newFolderId, task.Id, ct);
        newSiblings.Insert(Math.Min(request.Position, newSiblings.Count), task);
        Renumber(newSiblings);

        if (oldParentId != newParentId || oldFolderId != newFolderId)
        {
            Renumber(await SiblingsAsync(project.Id, oldParentId, oldFolderId, task.Id, ct));
            task.FolderId = newFolderId;
        }

        if (oldParentId != newParentId)
        {
            var now = DateTime.UtcNow;
            task.ParentId = newParentId;
            task.UpdatedAt = now;
            task.UpdatedById = userId;
            task.Activities.Add(new TaskActivity
            {
                Type = TaskActivityType.MOVED,
                ActorId = userId,
                CreatedAt = now,
                FromParentId = oldParentId,
                ToParentId = newParentId,
            });
        }

        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Soft-deletes a task and its whole subtree (same date and author), then compacts the
    /// positions of its remaining siblings. Their time entries, comments and files are hidden
    /// with them.
    /// </summary>
    public async Task DeleteAsync(string projectCode, string taskCode, long userId, CancellationToken ct = default)
    {
        var project = await projects.GetScopeAsync(projectCode, userId, ct);
        var tree = await LoadTreeAsync(project.Id, ct);
        var root = tree.FindByCode(taskCode) ?? throw NotFoundException.For("Task", taskCode);

        var ids = tree.DescendantIds(root.Id);
        ids.Add(root.Id);
        var subtree = await _dbContext.ProjectTasks.Where(t => ids.Contains(t.Id)).ToListAsync(ct);

        var now = DateTime.UtcNow;
        foreach (var task in subtree)
        {
            task.IsDeleted = true;
            task.DeletedAt = now;
            task.DeletedById = userId;
        }
        Renumber(await SiblingsAsync(project.Id, root.ParentId, root.FolderId, root.Id, ct));

        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Live siblings sharing one rank sequence: the children of <paramref name="parentId"/>, or for
    /// root tasks (<paramref name="parentId"/> null) the ones of <paramref name="folderId"/> (null = no folder).
    /// </summary>
    private IQueryable<ProjectTask> SiblingsOf(long projectId, long? parentId, long? folderId)
        => parentId is null
            ? LiveOf(projectId).Where(t => t.ParentId == null && t.FolderId == folderId)
            : LiveOf(projectId).Where(t => t.ParentId == parentId);

    /// <summary>Tracked siblings (see <see cref="SiblingsOf"/>), in order, without one task.</summary>
    private Task<List<ProjectTask>> SiblingsAsync(
        long projectId, long? parentId, long? folderId, long excludedId, CancellationToken ct)
        => SiblingsOf(projectId, parentId, folderId)
            .Where(t => t.Id != excludedId)
            .OrderBy(t => t.Position).ThenBy(t => t.Id)
            .ToListAsync(ct);

    private static void Renumber(List<ProjectTask> siblings)
    {
        for (var i = 0; i < siblings.Count; i++)
            siblings[i].Position = i;
    }
}
