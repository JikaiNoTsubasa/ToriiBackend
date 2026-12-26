using Torii.Api.Models;

namespace Torii.Api.Services.Tenancy;

/// <inheritdoc />
public sealed class TenantContext : ITenantContext
{
    private static readonly IReadOnlySet<TenantRole> NoRoles = new HashSet<TenantRole>();
    private static readonly IReadOnlySet<Feature> NoFeatures = new HashSet<Feature>();
    private static readonly IReadOnlySet<long> NoParties = new HashSet<long>();

    private int _bypassDepth;

    public long? TenantId => Access?.TenantId;
    public string? Slug => Access?.Slug;
    public string? Name => Access?.Name;
    public long UserId => Access?.UserId ?? 0;
    public bool IsSuperAdmin => Access?.IsSuperAdmin ?? false;
    public bool IsStaff => Access?.IsStaff ?? false;
    public bool IsPortalUser => Access is { IsStaff: false, IsSuperAdmin: false, PartyIds.Count: > 0 };
    public IReadOnlySet<TenantRole> Roles => Access?.Roles ?? NoRoles;
    public IReadOnlySet<Feature> Features => Access?.Features ?? NoFeatures;
    public IReadOnlySet<long> PartyIds => Access?.PartyIds ?? NoParties;
    public bool IsBypassed => _bypassDepth > 0;

    /// <summary>The resolved access (null = no tenant).</summary>
    internal TenantAccess? Access { get; private set; }

    public bool HasRole(TenantRole role) => Roles.Contains(role);
    public bool HasFeature(Feature feature) => Features.Contains(feature);

    public IDisposable Bypass()
    {
        _bypassDepth++;
        return new BypassScope(this);
    }

    /// <summary>Sets (or clears) the resolved access (see <see cref="TenantContextResolver"/>).</summary>
    internal void Set(TenantAccess? access) => Access = access;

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

/// <summary>
/// Access of a user to a tenant, as loaded by <see cref="TenantContextResolver"/>. A system
/// access (background work before the acting user is known) has <see cref="UserId"/> 0, no role
/// and no party.
/// </summary>
public sealed record TenantAccess(
    long TenantId,
    string Slug,
    string Name,
    long UserId,
    bool IsSuperAdmin,
    bool IsStaff,
    IReadOnlySet<Feature> Features,
    IReadOnlySet<TenantRole> Roles,
    IReadOnlySet<long> PartyIds);
