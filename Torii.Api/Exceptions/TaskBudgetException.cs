namespace Torii.Api.Exceptions;

/// <summary>
/// A task estimate breaks the budget rule (HTTP 409): the estimates of a task's direct children
/// must not add up to more than its own estimate. <see cref="Code"/> is
/// <c>TASK_BUDGET_EXCEEDED</c>; the ProblemDetails carries either <c>remainingBudgetMinutes</c>
/// (what the parent still allows a child) or <c>minimumEstimateMinutes</c> (what the children of
/// the task already use).
/// </summary>
public sealed class TaskBudgetException : ToriiException
{
    private TaskBudgetException(string message, string figure, int minutes) : base(message)
        => Extensions = new Dictionary<string, object?> { [figure] = minutes };

    /// <summary>The child's estimate exceeds what is left of its parent's estimate.</summary>
    public static TaskBudgetException ParentBudget(int remainingMinutes) => new(
        $"The estimate exceeds the parent task's remaining budget ({remainingMinutes} min).",
        "remainingBudgetMinutes", remainingMinutes);

    /// <summary>The task's estimate is lower than the sum of its children's estimates.</summary>
    public static TaskBudgetException BelowChildren(int minimumMinutes) => new(
        $"The estimate cannot be lower than the sum of the subtasks' estimates ({minimumMinutes} min).",
        "minimumEstimateMinutes", minimumMinutes);

    public override int StatusCode => StatusCodes.Status409Conflict;
    public override string Title => "Task budget exceeded";
    public override string Code => "TASK_BUDGET_EXCEEDED";
    public override IReadOnlyDictionary<string, object?> Extensions { get; }
}
