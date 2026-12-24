namespace Torii.Api.Models;

/// <summary>Platform roles, carried in the JWT role claim (above the tenants).</summary>
public static class PlatformRoles
{
    /// <summary>Sees and manages every tenant: <c>[Authorize(Roles = PlatformRoles.SuperAdmin)]</c>.</summary>
    public const string SuperAdmin = "SUPER_ADMIN";
}
