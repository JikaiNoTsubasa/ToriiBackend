using System.ComponentModel.DataAnnotations;
using Torii.Api.Models;

namespace Torii.Api.Dtos;

/// <summary>Tenant as managed by super admins (platform screens).</summary>
public record TenantDto(
    long Id,
    string Slug,
    string Name,
    bool IsActive,
    IReadOnlyList<Feature> Features,
    int MemberCount,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

/// <summary>
/// Tenant creation. <see cref="Features"/> defaults to TICKETS. The optional first tenant admin
/// follows the "add by email" rule: an existing account is linked, an unknown email creates one
/// (display name and initial password required then).
/// </summary>
public record CreateTenantRequest(
    [Required, MaxLength(128)] string Name,
    [Required, MaxLength(32)] string Slug,
    IReadOnlyList<Feature>? Features = null,
    [EmailAddress, MaxLength(256)] string? FirstAdminEmail = null,
    [MaxLength(128)] string? FirstAdminDisplayName = null,
    [MinLength(8)] string? FirstAdminPassword = null);

/// <summary>Tenant update by a super admin (the slug is immutable).</summary>
public record UpdateTenantRequest(
    [Required, MaxLength(128)] string Name,
    bool IsActive);

/// <summary>Replaces the enabled features of a tenant.</summary>
public record UpdateTenantFeaturesRequest(
    [Required] IReadOnlyList<Feature> Features);

/// <summary>Tenant settings, as seen by its tenant admins.</summary>
public record TenantSettingsDto(long Id, string Slug, string Name, IReadOnlyList<Feature> Features);

public record UpdateTenantSettingsRequest(
    [Required, MaxLength(128)] string Name);

/// <summary>Staff member of a tenant (tenant settings).</summary>
public record TenantMemberDto(
    long Id,
    UserRefDto User,
    string Email,
    bool IsActive,
    IReadOnlyList<TenantRole> Roles,
    IReadOnlyList<PartyRefDto> Teams,
    DateTime CreatedAt);

/// <summary>
/// Adds a staff member by email: an existing account is linked; an unknown email creates an
/// account (<see cref="DisplayName"/> and <see cref="Password"/> required then).
/// </summary>
public record AddTenantMemberRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [MaxLength(128)] string? DisplayName = null,
    [MinLength(8)] string? Password = null,
    IReadOnlyList<TenantRole>? Roles = null);

public record UpdateTenantMemberRequest(
    bool IsActive,
    [Required] IReadOnlyList<TenantRole> Roles);

/// <summary>The signed-in user and the tenants they can reach (<c>GET /api/me</c>).</summary>
public record MeDto(UserDto User, bool IsSuperAdmin, IReadOnlyList<MeTenantDto> Tenants);

/// <summary>
/// A tenant the user can reach: as staff (<see cref="IsStaff"/>, with <see cref="Roles"/>), as a
/// portal user (member of one of its customers, see <see cref="Parties"/>) or as super admin.
/// <see cref="Roles"/> are the effective ones (feature enabled).
/// </summary>
public record MeTenantDto(
    long Id,
    string Slug,
    string Name,
    bool IsActive,
    IReadOnlyList<Feature> Features,
    bool IsStaff,
    IReadOnlyList<TenantRole> Roles,
    IReadOnlyList<PartyRefDto> Parties,
    int UnreadNotifications);
