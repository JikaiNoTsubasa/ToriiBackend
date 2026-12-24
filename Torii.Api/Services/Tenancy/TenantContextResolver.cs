using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Services.Tenancy;

/// <summary>
/// Loads a user's access to a tenant into the scoped <see cref="TenantContext"/>. A tenant is
/// reachable when it is live and active, and the user is a super admin or an active staff
/// member; otherwise → 404 (never 403: the existence of a tenant is not revealed). Super admins
/// also reach disabled tenants.
/// </summary>
public sealed class TenantContextResolver(ToriiDbContext db, TenantContext context)
{
    /// <summary>Resolves the tenant of a request from its slug.</summary>
    public async Task ResolveAsync(string slug, long userId, CancellationToken ct = default)
    {
        var normalized = slug.Trim().ToLowerInvariant();
        var tenantId = await db.Tenants
            .AsNoTracking()
            .Where(t => t.Slug == normalized && !t.IsDeleted)
            .Select(t => (long?)t.Id)
            .FirstOrDefaultAsync(ct);

        context.Set(await LoadAsync(tenantId, userId, ct)
                    ?? throw new NotFoundException($"Organization '{slug}' was not found."));
    }

    /// <summary>
    /// Enters a tenant for background work acting as <paramref name="userId"/> (e.g. the inbound
    /// email worker); 404 when that user cannot reach it.
    /// </summary>
    public async Task EnterAsync(long tenantId, long userId, CancellationToken ct = default)
        => context.Set(await LoadAsync(tenantId, userId, ct)
                       ?? throw NotFoundException.For("Organization", tenantId));

    /// <summary>The access of the user to the tenant, or null when it is not reachable.</summary>
    public async Task<TenantAccess?> LoadAsync(long? tenantId, long userId, CancellationToken ct = default)
    {
        if (tenantId is null)
            return null;

        var tenant = await db.Tenants
            .AsNoTracking()
            .Where(t => t.Id == tenantId && !t.IsDeleted)
            .Select(t => new
            {
                t.Id,
                t.Slug,
                t.Name,
                t.IsActive,
                Features = t.Features.Select(f => f.Feature).ToList(),
            })
            .FirstOrDefaultAsync(ct);
        if (tenant is null)
            return null;

        var isSuperAdmin = await db.Users
            .AnyAsync(u => u.Id == userId && u.IsSuperAdmin && u.IsActive && !u.IsDeleted, ct);
        if (!tenant.IsActive && !isSuperAdmin)
            return null;

        // No tenant is resolved yet: the membership is read past the tenant filter.
        var heldRoles = await db.TenantMembers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(m => m.TenantId == tenant.Id && m.UserId == userId && m.IsActive && !m.IsDeleted
                        && m.User.IsActive && !m.User.IsDeleted)
            .Select(m => m.Roles.Select(r => r.Role).ToList())
            .FirstOrDefaultAsync(ct);

        var isStaff = heldRoles is not null;
        if (!isStaff && !isSuperAdmin)
            return null;

        var features = tenant.Features.ToHashSet();
        var roles = (isSuperAdmin ? Enum.GetValues<TenantRole>() : heldRoles!.AsEnumerable())
            .Where(r => TenantRoles.IsAvailable(r, features))
            .ToHashSet();

        return new TenantAccess(tenant.Id, tenant.Slug, tenant.Name, userId, isSuperAdmin, isStaff, features, roles);
    }
}
