namespace Torii.Api.Models;

/// <summary>
/// Project category of a tenant (R35), managed by its tenant admins and project managers. Names
/// are unique per tenant among live categories; a category still used by a live project cannot
/// be deleted.
/// </summary>
public class ProjectCategory : TenantEntity
{
    public string Name { get; set; } = null!;

    public ICollection<Project> Projects { get; set; } = [];
}
