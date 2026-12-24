namespace Torii.Api.Models;

/// <summary>Role of a staff member inside one tenant (not carried in the JWT).</summary>
public enum TenantRole
{
    /// <summary>Tenant settings: members and roles, teams, customers, edges, mailboxes, categories.</summary>
    TENANT_ADMIN,

    /// <summary>Creates, edits and deletes projects, manages project categories.</summary>
    PROJECT_MANAGER,
}

public static class TenantRoles
{
    /// <summary>Feature a role needs to grant anything (null = always available).</summary>
    public static Feature? RequiredFeature(TenantRole role) => role switch
    {
        TenantRole.PROJECT_MANAGER => Feature.PROJECTS,
        _ => null,
    };

    /// <summary>Whether <paramref name="role"/> grants something with these features enabled.</summary>
    public static bool IsAvailable(TenantRole role, IReadOnlySet<Feature> features)
        => RequiredFeature(role) is not { } feature || features.Contains(feature);
}
