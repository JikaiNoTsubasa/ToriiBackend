using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Services.Tenancy;

/// <summary>
/// Loads a user's access to a tenant into the scoped <see cref="TenantContext"/>. A tenant is
/// reachable when it is live and active, and the user is a super admin, an active staff member,
/// or a member of one of its live customers (portal user); otherwise → 404 (never 403: the
/// existence of a tenant is not revealed). Super admins also reach disabled tenants.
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
    /// Enters a tenant for background work before any acting user is known (no role, no party):
    /// enough for the tenant's own rows (e.g. the inbound email worker storing an email).
    /// </summary>
    public async Task EnterSystemAsync(long tenantId, CancellationToken ct = default)
    {
        var tenant = await db.Tenants
                         .AsNoTracking()
                         .Where(t => t.Id == tenantId && !t.IsDeleted)
                         .Select(t => new { t.Id, t.Slug, t.Name, Features = t.Features.Select(f => f.Feature).ToList() })
                         .FirstOrDefaultAsync(ct)
                     ?? throw NotFoundException.For("Organization", tenantId);
        context.Set(new TenantAccess(tenant.Id, tenant.Slug, tenant.Name, 0, false, false,
            tenant.Features.ToHashSet(), new HashSet<TenantRole>(), new HashSet<long>()));
    }

    /// <summary>
    /// Acts as <paramref name="userId"/> in a tenant until the result is disposed (then the
    /// previous access comes back): background work on behalf of a user, e.g. an email processed
    /// as its sender. Null when that user cannot reach the tenant.
    /// </summary>
    public async Task<IDisposable?> ActAsAsync(long tenantId, long userId, CancellationToken ct = default)
    {
        var access = await LoadAsync(tenantId, userId, ct);
        if (access is null)
            return null;

        var previous = context.Access;
        context.Set(access);
        return new Restore(context, previous);
    }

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

        var user = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId && u.IsActive && !u.IsDeleted)
            .Select(u => new { u.IsSuperAdmin })
            .FirstOrDefaultAsync(ct);
        if (user is null || (!tenant.IsActive && !user.IsSuperAdmin))
            return null;

        // No tenant is resolved yet: the membership is read past the tenant filter.
        var heldRoles = await db.TenantMembers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(m => m.TenantId == tenant.Id && m.UserId == userId && m.IsActive && !m.IsDeleted)
            .Select(m => m.Roles.Select(r => r.Role).ToList())
            .FirstOrDefaultAsync(ct);
        var isStaff = heldRoles is not null;

        // Teams count for active staff members only (R22); customers for anyone.
        var parties = await db.Parties
            .AsNoTracking()
            .Where(p => p.TenantId == tenant.Id && !p.IsDeleted && p.Members.Any(u => u.Id == userId))
            .Select(p => new { p.Id, p.Kind })
            .ToListAsync(ct);
        var partyIds = parties
            .Where(p => p.Kind == PartyKind.CUSTOMER || isStaff)
            .Select(p => p.Id)
            .ToHashSet();

        if (!isStaff && !user.IsSuperAdmin && partyIds.Count == 0)
            return null;

        var features = tenant.Features.ToHashSet();
        IEnumerable<TenantRole> granted = user.IsSuperAdmin ? Enum.GetValues<TenantRole>() : heldRoles ?? [];
        var roles = granted.Where(r => TenantRoles.IsAvailable(r, features)).ToHashSet();

        return new TenantAccess(
            tenant.Id, tenant.Slug, tenant.Name, userId, user.IsSuperAdmin, isStaff, features, roles, partyIds);
    }

    private sealed class Restore(TenantContext context, TenantAccess? previous) : IDisposable
    {
        public void Dispose() => context.Set(previous);
    }
}
