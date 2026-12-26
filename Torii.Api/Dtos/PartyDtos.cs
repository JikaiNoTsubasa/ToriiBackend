using System.ComponentModel.DataAnnotations;
using Torii.Api.Models;

namespace Torii.Api.Dtos;

/// <summary>
/// Party reference (team or customer) with its tenant, so the UI can flag the parties of other
/// tenants ("Party · Tenant") in shared channels and cross-tenant edges.
/// </summary>
public record PartyRefDto(long Id, string Name, PartyKind Kind, long TenantId, string TenantName);

/// <summary>Team or customer as listed in the tenant settings.</summary>
public record PartyListItemDto(long Id, string Name, int MemberCount, DateTime CreatedAt);

/// <summary>Member of a team or customer.</summary>
public record PartyMemberDto(UserRefDto User, string Email, bool IsActive);

/// <summary>Team or customer details with its members.</summary>
public record PartyDetailDto(
    long Id,
    string Name,
    PartyKind Kind,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    IReadOnlyList<PartyMemberDto> Members);

/// <summary>Team or customer creation / rename.</summary>
public record PartyUpsertRequest([Required, MaxLength(128)] string Name);

/// <summary>Adds a staff member of the tenant to a team.</summary>
public record AddTeamMemberRequest([Range(1, long.MaxValue)] long UserId);

/// <summary>
/// Adds a portal user to a customer by email: an existing account is linked; an unknown email
/// creates an account (<see cref="DisplayName"/> and <see cref="Password"/> required then).
/// </summary>
public record AddCustomerMemberRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [MaxLength(128)] string? DisplayName = null,
    [MinLength(8)] string? Password = null);
