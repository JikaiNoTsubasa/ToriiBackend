using Torii.Api.Models;

namespace Torii.Api.Services.Tenancy;

/// <inheritdoc />
public sealed class TenantContext : ITenantContext
{
    private static readonly IReadOnlySet<TenantRole> NoRoles = new HashSet<TenantRole>();
    private static readonly IReadOnlySet<Feature> NoFeatures = new HashSet<Feature>();

    private int _bypassDepth;

    public long? TenantId { get; private set; }
    public string? Slug { get; private set; }
    public string? Name { get; private set; }
    public long UserId { get; private set; }
    public bool IsSuperAdmin { get; private set; }
    public bool IsStaff { get; private set; }
    public IReadOnlySet<TenantRole> Roles { get; private set; } = NoRoles;
    public IReadOnlySet<Feature> Features { get; private set; } = NoFeatures;
    public bool IsBypassed => _bypassDepth > 0;

    public bool HasRole(TenantRole role) => Roles.Contains(role);
    public bool HasFeature(Feature feature) => Features.Contains(feature);

    public IDisposable Bypass()
    {
        _bypassDepth++;
        return new BypassScope(this);
    }

    /// <summary>Sets the resolved access (see <see cref="TenantContextResolver"/>).</summary>
    internal void Set(TenantAccess access)
    {
        TenantId = access.TenantId;
        Slug = access.Slug;
        Name = access.Name;
        UserId = access.UserId;
        IsSuperAdmin = access.IsSuperAdmin;
        IsStaff = access.IsStaff;
        Features = access.Features;
        Roles = access.Roles;
    }

    private sealed class BypassScope(TenantContext context) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            context._bypassDepth--;
        }
    }
}

/// <summary>Access of a user to a tenant, as loaded by <see cref="TenantContextResolver"/>.</summary>
public sealed record TenantAccess(
    long TenantId,
    string Slug,
    string Name,
    long UserId,
    bool IsSuperAdmin,
    bool IsStaff,
    IReadOnlySet<Feature> Features,
    IReadOnlySet<TenantRole> Roles);
