using System.ComponentModel.DataAnnotations;
using Torii.Api.Models;

namespace Torii.Api.Dtos;

/// <summary>Task category of a project, with its number of live tasks.</summary>
public record TaskCategoryDto(long Id, string Name, int TaskCount);

/// <summary>Minimal task category reference (id + name).</summary>
public record TaskCategoryRefDto(long Id, string Name);

/// <summary>Task category creation / rename.</summary>
public record TaskCategoryUpsertRequest(
    [Required, MaxLength(64)] string Name);

/// <summary>Minimal task reference (code + title).</summary>
public record TaskRefDto(string Code, string Title);

/// <summary>Ticket a task was created for (number + title).</summary>
public record TaskTicketDto(string Number, string Title);

/// <summary>
/// Task as listed (flat; the client builds the tree from <see cref="ParentId"/> and
/// <see cref="Position"/>). <see cref="BookedMinutes"/> = time booked on the task itself,
/// <see cref="RolledUpBookedMinutes"/> = the same plus every live descendant's.
/// </summary>
public record TaskListItemDto(
    long Id,
    string Code,
    long? ParentId,
    long? FolderId,
    int Position,
    string Title,
    ProjectTaskStatus Status,
    TaskCategoryRefDto Category,
    IReadOnlyList<UserRefDto> Responsibles,
    int? EstimatedMinutes,
    int BookedMinutes,
    int RolledUpBookedMinutes,
    int ChildCount,
    int CommentCount,
    DateTime? UpdatedAt);

/// <summary>
/// Task details. <see cref="Ancestors"/> = path from the root task to the parent;
/// <see cref="RemainingBudgetMinutes"/> = own estimate minus the children's estimates (null
/// without estimate); <see cref="IsResponsible"/> = the signed-in user may book time.
/// </summary>
public record TaskDetailsDto(
    long Id,
    string Code,
    long? ParentId,
    long? FolderId,
    int Position,
    string Title,
    string? Description,
    ProjectTaskStatus Status,
    TaskCategoryRefDto Category,
    IReadOnlyList<UserRefDto> Responsibles,
    int? EstimatedMinutes,
    int BookedMinutes,
    int RolledUpBookedMinutes,
    int ChildCount,
    int DescendantCount,
    int CommentCount,
    int? RemainingBudgetMinutes,
    TaskRefDto? Parent,
    IReadOnlyList<TaskRefDto> Ancestors,
    TaskTicketDto? Ticket,
    UserRefDto CreatedBy,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    bool IsResponsible);

/// <summary>
/// Task creation, as a root task (in <see cref="FolderId"/>, null = no folder) or under
/// <see cref="ParentCode"/> (the folder is then ignored). <see cref="TicketNumber"/> links a root
/// task to a ticket the user sees, when the project's customer takes part in it (one task per
/// ticket).
/// </summary>
public record CreateTaskRequest(
    [Required, MaxLength(200)] string Title,
    [MaxLength(100_000)] string? Description,
    string? ParentCode,
    [Range(1, long.MaxValue)] long CategoryId,
    [Range(1, 1_000_000)] int? EstimatedMinutes,
    IReadOnlyList<long>? ResponsibleIds,
    ProjectTaskStatus Status = ProjectTaskStatus.TODO,
    long? FolderId = null,
    string? TicketNumber = null);

/// <summary>
/// Task update; <see cref="ResponsibleIds"/> replaces the whole set. <see cref="FolderId"/> only
/// applies to a root task (a new folder puts it last there).
/// </summary>
public record UpdateTaskRequest(
    [Required, MaxLength(200)] string Title,
    [MaxLength(100_000)] string? Description,
    [Range(1, long.MaxValue)] long CategoryId,
    [Range(1, 1_000_000)] int? EstimatedMinutes,
    IReadOnlyList<long>? ResponsibleIds,
    ProjectTaskStatus Status,
    long? FolderId = null);

public record UpdateTaskStatusRequest(ProjectTaskStatus Status);

/// <summary>
/// Moves a task under <see cref="ParentCode"/>, or to the root in <see cref="FolderId"/> (null =
/// no folder; ignored for a subtask), at <see cref="Position"/> among its new siblings (beyond
/// the end = last).
/// </summary>
public record MoveTaskRequest(
    string? ParentCode,
    [Range(0, int.MaxValue)] int Position,
    long? FolderId = null);

/// <summary>Folder of the task list; <see cref="TaskCount"/> = root tasks filed directly in it.</summary>
public record TaskFolderDto(long Id, long? ParentId, int Position, string Name, int TaskCount);

/// <summary>Folder creation, last among the folders of <see cref="ParentId"/> (null = top level).</summary>
public record CreateTaskFolderRequest(
    [Required, MaxLength(100)] string Name,
    long? ParentId);

public record RenameTaskFolderRequest(
    [Required, MaxLength(100)] string Name);

/// <summary>Moves a folder into <see cref="ParentId"/> (null = top level) at <see cref="Position"/>.</summary>
public record MoveTaskFolderRequest(
    long? ParentId,
    [Range(0, int.MaxValue)] int Position);

/// <summary>Time figures of a task after a booking. <see cref="OverBudget"/>: rolled-up time above the estimate.</summary>
public record TaskProgressDto(int? EstimatedMinutes, int BookedMinutes, int RolledUpBookedMinutes, bool OverBudget);

public record TimeEntryDto(
    long Id,
    UserRefDto User,
    DateOnly WorkDate,
    int Minutes,
    string? Comment,
    DateTime CreatedAt,
    bool IsMine);

/// <summary>Time booking (creation or update of one's own entry).</summary>
public record TimeEntryRequest(
    DateOnly WorkDate,
    [Range(1, 1440)] int Minutes,
    [MaxLength(500)] string? Comment);

/// <summary>The saved entry and the task's new progress (to refresh the bar).</summary>
public record TimeBookingResultDto(TimeEntryDto Entry, TaskProgressDto Progress);

/// <summary>Comment of a task's discussion; <see cref="Content"/> is null once deleted.</summary>
public record TaskCommentDto(
    long Id,
    UserRefDto Author,
    string? Content,
    DateTime CreatedAt,
    DateTime? EditedAt,
    bool IsDeleted,
    bool IsMine);

public record TaskCommentRequest(
    [Required, MaxLength(20_000)] string Content);

public record TaskFileDto(
    long Id,
    string FileName,
    string ContentType,
    long Size,
    UserRefDto UploadedBy,
    DateTime UploadedAt,
    bool IsMine);

/// <summary>
/// Event of a task's history, its payload resolved to names. Only the fields relevant to
/// <see cref="Type"/> are set.
/// </summary>
public record TaskActivityDto(
    long Id,
    TaskActivityType Type,
    UserRefDto Actor,
    DateTime CreatedAt,
    ProjectTaskStatus? FromStatus,
    ProjectTaskStatus? ToStatus,
    string? FromCategory,
    string? ToCategory,
    int? FromMinutes,
    int? ToMinutes,
    UserRefDto? User,
    TaskRefDto? FromParent,
    TaskRefDto? ToParent,
    string? FileName);

/// <summary>Task linked to a ticket, as shown on the ticket.</summary>
public record TicketLinkedTaskDto(
    string ProjectCode,
    string ProjectName,
    string Code,
    string Title,
    ProjectTaskStatus Status);

/// <summary>Project in which a task can be created for a ticket.</summary>
public record TicketTaskProjectDto(string Code, string Name, string CustomerName);

/// <summary>
/// Task side of a ticket. <see cref="Task"/> = the linked task when the user sees its project;
/// <see cref="HasTask"/> = a task exists (even in a project the user does not see), so no other
/// one can be created; <see cref="Projects"/> = projects of the user whose customer takes part in
/// the ticket (empty when a task exists).
/// </summary>
public record TicketTaskLinkDto(
    TicketLinkedTaskDto? Task,
    bool HasTask,
    IReadOnlyList<TicketTaskProjectDto> Projects);
