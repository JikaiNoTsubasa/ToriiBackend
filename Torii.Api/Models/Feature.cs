namespace Torii.Api.Models;

/// <summary>Module that can be switched on for a tenant (by super admins).</summary>
public enum Feature
{
    TICKETS,
    PROJECTS,
}

/// <summary>Feature enabled for a tenant (removing the row disables it; its data is kept).</summary>
public class TenantFeature
{
    public long TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;

    public Feature Feature { get; set; }
}
