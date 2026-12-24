using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Managers;

/// <summary>
/// Tenants, managed by super admins (platform level: works across tenants, so the tenant
/// filters are ignored and writes of tenant-owned rows go through <see cref="ITenantContext.Bypass"/>).
/// Deletion is a soft delete; a slug is never reused, even after deletion. Also answers
/// <c>GET /api/me</c> (the tenants a user can reach).
/// </summary>
public partial class TenantManager(ToriiDbContext db, ITenantContext tenant, UserManager users) : ToriManager(db)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    /// <summary>Features of a new tenant when the request names none.</summary>
    private static readonly Feature[] DefaultFeatures = [Feature.TICKETS];

    private IQueryable<Tenant> Live => _dbContext.Tenants.IgnoreQueryFilters().Where(t => !t.IsDeleted);

    /// <summary>One page of the live tenants, by name, filtered by name or slug.</summary>
    public async Task<PagedResult<TenantDto>> ListAsync(string? search, int page, int pageSize, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var query = Live.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{EscapeLike(search.Trim())}%";
            query = query.Where(t => EF.Functions.ILike(t.Name, pattern, "\\")
                                  || EF.Functions.ILike(t.Slug, pattern, "\\"));
        }

        var total = await query.CountAsync(ct);
        var items = await Project(query.OrderBy(t => t.Name).ThenBy(t => t.Id)
                                       .Skip((page - 1) * pageSize).Take(pageSize))
            .ToListAsync(ct);
        return new PagedResult<TenantDto>(items, page, pageSize, total);
    }

    public async Task<TenantDto> GetAsync(long id, CancellationToken ct = default)
        => await Project(Live.AsNoTracking().Where(t => t.Id == id)).FirstOrDefaultAsync(ct)
           ?? throw NotFoundException.For("Organization", id);

    /// <summary>
    /// Creates a tenant with its features and, optionally, its first tenant admin, in one
    /// transaction. 409 when the name or the slug is taken (the slug also by a deleted tenant).
    /// </summary>
    public async Task<TenantDto> CreateAsync(CreateTenantRequest request, long actorId, CancellationToken ct = default)
    {
        var name = NormalizeName(request.Name);
        var slug = NormalizeSlug(request.Slug);
        await EnsureNameAvailableAsync(name, excludedId: null, ct);
        if (await _dbContext.Tenants.IgnoreQueryFilters().AnyAsync(t => t.Slug == slug, ct))
            throw new ConflictException("This identifier is already used by another organization.");

        await using var transaction = await _dbContext.Database.BeginTransactionAsync(ct);

        var created = new Tenant
        {
            Name = name,
            Slug = slug,
            CreatedById = actorId,
            UpdatedAt = null,
        };
        foreach (var feature in (request.Features ?? DefaultFeatures).Distinct())
            created.Features.Add(new TenantFeature { Feature = feature });
        _dbContext.Tenants.Add(created);
        await _dbContext.SaveChangesAsync(ct);

        // R3: every tenant starts with a team named after it (an ordinary team afterwards).
        var defaultTeam = new Team
        {
            TenantId = created.Id,
            Name = name,
            CreatedById = actorId,
            UpdatedAt = null,
        };
        _dbContext.Parties.Add(defaultTeam);

        if (!string.IsNullOrWhiteSpace(request.FirstAdminEmail))
        {
            var admin = await users.FindOrCreateAsync(
                request.FirstAdminEmail, request.FirstAdminDisplayName, request.FirstAdminPassword, actorId, ct);
            defaultTeam.Members.Add(admin);
            using (tenant.Bypass())
            {
                _dbContext.TenantMembers.Add(new TenantMember
                {
                    TenantId = created.Id,
                    UserId = admin.Id,
                    CreatedById = actorId,
                    UpdatedAt = null,
                    Roles = [new TenantMemberRole { Role = TenantRole.TENANT_ADMIN }],
                });
                await _dbContext.SaveChangesAsync(ct);
            }
        }
        else
        {
            await _dbContext.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return await GetAsync(created.Id, ct);
    }

    /// <summary>Renames and enables / disables a tenant (a disabled tenant is reachable by super admins only).</summary>
    public async Task<TenantDto> UpdateAsync(long id, UpdateTenantRequest request, long actorId, CancellationToken ct = default)
    {
        var entity = await FindTrackedAsync(id, ct);
        var name = NormalizeName(request.Name);
        if (!string.Equals(name, entity.Name, StringComparison.OrdinalIgnoreCase))
            await EnsureNameAvailableAsync(name, excludedId: id, ct);

        entity.Name = name;
        entity.IsActive = request.IsActive;
        Touch(entity, actorId);
        await _dbContext.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Replaces the enabled features; the data of a disabled feature is kept.</summary>
    public async Task<TenantDto> UpdateFeaturesAsync(long id, UpdateTenantFeaturesRequest request, long actorId, CancellationToken ct = default)
    {
        var entity = await _dbContext.Tenants
                         .IgnoreQueryFilters()
                         .Include(t => t.Features)
                         .FirstOrDefaultAsync(t => t.Id == id && !t.IsDeleted, ct)
                     ?? throw NotFoundException.For("Organization", id);

        var wanted = request.Features.ToHashSet();
        foreach (var removed in entity.Features.Where(f => !wanted.Contains(f.Feature)).ToList())
            entity.Features.Remove(removed);
        foreach (var added in wanted.Where(f => entity.Features.All(x => x.Feature != f)))
            entity.Features.Add(new TenantFeature { Feature = added });

        Touch(entity, actorId);
        await _dbContext.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Live teams and customers of a tenant (to build cross-tenant edges).</summary>
    public async Task<IReadOnlyList<PartyRefDto>> ListPartiesAsync(long id, CancellationToken ct = default)
    {
        await GetAsync(id, ct);
        return await _dbContext.Parties
            .AsNoTracking()
            .Where(p => p.TenantId == id && !p.IsDeleted)
            .OrderBy(p => p.Kind).ThenBy(p => p.Name)
            .Select(TicketEdgeManager.ToPartyRef)
            .ToListAsync(ct);
    }

    /// <summary>Soft delete: the tenant becomes unreachable, its slug stays reserved.</summary>
    public async Task DeleteAsync(long id, long actorId, CancellationToken ct = default)
    {
        var entity = await FindTrackedAsync(id, ct);
        entity.IsDeleted = true;
        entity.IsActive = false;
        entity.DeletedAt = DateTime.UtcNow;
        entity.DeletedById = actorId;
        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The user and the tenants they can reach (R20): live and active tenants where they are an
    /// active staff member or a member of a live customer (portal user), and every live tenant for
    /// a super admin (disabled ones included); with their parties and unread notifications.
    /// </summary>
    public async Task<MeDto> GetMeAsync(long userId, CancellationToken ct = default)
    {
        var user = await _dbContext.Users
                       .AsNoTracking()
                       .FirstOrDefaultAsync(u => u.Id == userId && u.IsActive && !u.IsDeleted, ct)
                   ?? throw new AuthenticationException("User could not be identified.");

        var memberships = await _dbContext.TenantMembers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(m => m.UserId == userId && m.IsActive && !m.IsDeleted)
            .Select(m => new { m.TenantId, Roles = m.Roles.Select(r => r.Role).ToList() })
            .ToListAsync(ct);
        var rolesByTenant = memberships.ToDictionary(m => m.TenantId, m => m.Roles);
        var memberTenantIds = rolesByTenant.Keys.ToList();

        // Customers grant access as portal users (R17); teams only count for staff members (R22).
        var parties = await _dbContext.Parties
            .AsNoTracking()
            .Where(p => !p.IsDeleted && !p.Tenant.IsDeleted && p.Members.Any(u => u.Id == userId))
            .Select(TicketEdgeManager.ToPartyRef)
            .ToListAsync(ct);
        var partiesByTenant = parties
            .Where(p => p.Kind == PartyKind.CUSTOMER || rolesByTenant.ContainsKey(p.TenantId))
            .ToLookup(p => p.TenantId);
        var portalTenantIds = partiesByTenant.Select(g => g.Key).ToList();

        var reachable = user.IsSuperAdmin
            ? Live
            : Live.Where(t => t.IsActive && (memberTenantIds.Contains(t.Id) || portalTenantIds.Contains(t.Id)));
        var tenants = await reachable
            .AsNoTracking()
            .OrderBy(t => t.Name)
            .Select(t => new { t.Id, t.Slug, t.Name, t.IsActive, Features = t.Features.Select(f => f.Feature).ToList() })
            .ToListAsync(ct);

        var unread = await _dbContext.Notifications
            .Where(n => n.UserId == userId && n.ReadAt == null && n.TenantId != null)
            .GroupBy(n => n.TenantId!.Value)
            .Select(g => new { TenantId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.TenantId, g => g.Count, ct);

        var items = tenants.Select(t =>
        {
            var features = t.Features.ToHashSet();
            var isStaff = rolesByTenant.TryGetValue(t.Id, out var held);
            IEnumerable<TenantRole> granted = user.IsSuperAdmin ? Enum.GetValues<TenantRole>() : held ?? [];
            var roles = granted.Where(r => TenantRoles.IsAvailable(r, features)).Order().ToList();
            return new MeTenantDto(
                t.Id, t.Slug, t.Name, t.IsActive, t.Features.Order().ToList(), isStaff, roles,
                partiesByTenant[t.Id].OrderBy(p => p.Kind).ThenBy(p => p.Name).ToList(),
                unread.GetValueOrDefault(t.Id));
        }).ToList();

        return new MeDto(UserDto.From(user), user.IsSuperAdmin, items);
    }

    private static IQueryable<TenantDto> Project(IQueryable<Tenant> query) => query
        .Select(t => new TenantDto(
            t.Id,
            t.Slug,
            t.Name,
            t.IsActive,
            t.Features.Select(f => f.Feature).OrderBy(f => f).ToList(),
            t.Members.Count(m => !m.IsDeleted),
            t.CreatedAt,
            t.UpdatedAt));

    private async Task<Tenant> FindTrackedAsync(long id, CancellationToken ct)
        => await Live.FirstOrDefaultAsync(t => t.Id == id, ct)
           ?? throw NotFoundException.For("Organization", id);

    private async Task EnsureNameAvailableAsync(string name, long? excludedId, CancellationToken ct)
    {
        var lowered = name.ToLower();
        if (await Live.AnyAsync(t => t.Name.ToLower() == lowered && t.Id != excludedId, ct))
            throw new ConflictException("An organization with this name already exists.");
    }

    private static void Touch(Tenant entity, long actorId)
    {
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedById = actorId;
    }

    internal static string NormalizeName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length > 0
            ? trimmed
            : throw new ValidationException(new Dictionary<string, string[]> { ["name"] = ["Name is required."] });
    }

    /// <summary>2–32 chars, lowercase letters, digits and dashes, starting with a letter.</summary>
    private static string NormalizeSlug(string slug)
    {
        var normalized = slug.Trim().ToLowerInvariant();
        return SlugPattern().IsMatch(normalized)
            ? normalized
            : throw new ValidationException(new Dictionary<string, string[]>
            {
                ["slug"] = ["The identifier must be 2 to 32 lowercase letters, digits or dashes, starting with a letter."],
            });
    }

    [GeneratedRegex("^[a-z][a-z0-9-]{1,31}$")]
    private static partial Regex SlugPattern();

    /// <summary>Escapes LIKE wildcards typed by the user.</summary>
    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
