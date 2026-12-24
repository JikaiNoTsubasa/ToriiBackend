namespace Torii.Api.Models;

/// <summary>
/// Row owned by one tenant. Every such entity is filtered on the request's tenant by a global
/// query filter, and its <see cref="TenantId"/> is set and checked on save (see ToriiDbContext).
/// </summary>
public interface ITenantOwned
{
    long TenantId { get; set; }
}

/// <summary><see cref="Entity"/> owned by one tenant.</summary>
public abstract class TenantEntity : Entity, ITenantOwned
{
    public long TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;
}
