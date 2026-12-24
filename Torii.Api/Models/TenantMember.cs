namespace Torii.Api.Models;

/// <summary>
/// Staff membership: <see cref="User"/> works for the tenant, with 0..N <see cref="Roles"/>.
/// <see cref="Entity.IsActive"/> = active in this tenant only (the account is untouched).
/// Removal is a soft delete; one live membership per (tenant, user).
/// </summary>
public class TenantMember : TenantEntity
{
    public long UserId { get; set; }
    public User User { get; set; } = null!;

    public ICollection<TenantMemberRole> Roles { get; set; } = [];
}

/// <summary>Role held by a staff member (removing the row withdraws it).</summary>
public class TenantMemberRole
{
    public long TenantMemberId { get; set; }
    public TenantMember TenantMember { get; set; } = null!;

    public TenantRole Role { get; set; }
}
