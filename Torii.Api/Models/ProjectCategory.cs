namespace Torii.Api.Models;

/// <summary>
/// Global project category, managed by administrators. Names are unique among live
/// categories; a category still used by a live project cannot be deleted.
/// </summary>
public class ProjectCategory : Entity
{
    public string Name { get; set; } = null!;

    public ICollection<Project> Projects { get; set; } = [];
}
