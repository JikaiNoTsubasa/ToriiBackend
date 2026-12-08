using System.ComponentModel.DataAnnotations;

namespace Torii.Api.Dtos;

/// <summary>Project category as listed in the administration (<see cref="ProjectCount"/> = live projects).</summary>
public record ProjectCategoryDto(long Id, string Name, int ProjectCount, DateTime CreatedAt, DateTime? UpdatedAt);

/// <summary>Project category creation / rename.</summary>
public record ProjectCategoryUpsertRequest(
    [Required, MaxLength(128)] string Name);

/// <summary>Minimal project category reference (id + name).</summary>
public record ProjectCategoryRefDto(long Id, string Name);

/// <summary>Project as listed / shown to the members of its customer.</summary>
public record ProjectDto(
    long Id,
    string Code,
    string Name,
    ProjectCategoryRefDto Category,
    CustomerRefDto Customer,
    UserRefDto CreatedBy,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

/// <summary>
/// Project list query: <see cref="Search"/> matches the code or the name (case-insensitive);
/// <see cref="CategoryIds"/> / <see cref="CustomerIds"/> keep the projects of one of those
/// categories / customers (null = any).
/// </summary>
public record ProjectListQuery(
    string? Search,
    IReadOnlyCollection<long>? CategoryIds,
    IReadOnlyCollection<long>? CustomerIds,
    int Page,
    int PageSize,
    ProjectSortField Sort = ProjectSortField.CREATED_AT,
    SortDirection Direction = SortDirection.DESC);

/// <summary>Sort column of the project list (ties: newest first).</summary>
public enum ProjectSortField
{
    CREATED_AT,
    CODE,
    NAME,
    /// <summary>Category name.</summary>
    CATEGORY,
    /// <summary>Customer name.</summary>
    CUSTOMER,
    /// <summary>Creator's display name.</summary>
    CREATED_BY,
}

/// <summary>
/// Choices of the project form: the signed-in user's customers (a project is created for one
/// of them) and the live categories.
/// </summary>
public record ProjectOptionsDto(IReadOnlyList<CustomerRefDto> Customers, IReadOnlyList<ProjectCategoryRefDto> Categories);

/// <summary>Project creation for <see cref="CustomerId"/> (a customer of the signed-in user).</summary>
public record CreateProjectRequest(
    [Required, MaxLength(200)] string Name,
    [Range(1, long.MaxValue)] long CategoryId,
    [Range(1, long.MaxValue)] long CustomerId);

/// <summary>Project update (the customer cannot change).</summary>
public record UpdateProjectRequest(
    [Required, MaxLength(200)] string Name,
    [Range(1, long.MaxValue)] long CategoryId);

/// <summary>Whether the Projects feature is enabled for the user (one of their customers has the flag).</summary>
public record ProjectAccessDto(bool Enabled);
