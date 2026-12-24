using Torii.Api.Models;

namespace Torii.Api.Services.Tenancy;

/// <summary>
/// Tenant of the current request (from the <c>{tenant}</c> route value, or entered explicitly by
/// background work) with the signed-in user's access in it. Scoped. Feeds the tenant query
/// filters of ToriiDbContext: with no tenant resolved, tenant-owned rows are invisible.
/// </summary>
public interface ITenantContext
{
    /// <summary>Null when no tenant is resolved (global endpoints).</summary>
    long? TenantId { get; }

    string? Slug { get; }
    string? Name { get; }

    long UserId { get; }
    bool IsSuperAdmin { get; }

    /// <summary>Active staff member of the tenant.</summary>
    bool IsStaff { get; }

    /// <summary>Effective roles: held (or granted to a super admin) and whose feature is enabled.</summary>
    IReadOnlySet<TenantRole> Roles { get; }

    IReadOnlySet<Feature> Features { get; }

    /// <summary>The tenant query filters are switched off (platform managers only, see <see cref="Bypass"/>).</summary>
    bool IsBypassed { get; }

    bool HasRole(TenantRole role);
    bool HasFeature(Feature feature);

    /// <summary>
    /// Switches the tenant query filters and the write guard off until disposed: for platform
    /// managers working across tenants. Never use it in a tenant-scoped manager.
    /// </summary>
    IDisposable Bypass();
}
