namespace Torii.Api.Models;

/// <summary>
/// Legal entity using Torii (S2i Evolution, Sportz…): owns its data, numbering and
/// configuration. Managed by super admins. <see cref="Slug"/> identifies it in URLs
/// (<c>/t/{slug}</c>): lowercase, immutable, never reused (also among deleted tenants).
/// A disabled (<see cref="Entity.IsActive"/>) or deleted tenant is reachable by super admins only.
/// </summary>
public class Tenant : Entity
{
    public string Name { get; set; } = null!;

    public string Slug { get; set; } = null!;

    /// <summary>Modules switched on for the tenant.</summary>
    public ICollection<TenantFeature> Features { get; set; } = [];

    /// <summary>Staff members.</summary>
    public ICollection<TenantMember> Members { get; set; } = [];
}
