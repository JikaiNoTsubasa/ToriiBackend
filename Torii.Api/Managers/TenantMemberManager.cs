using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Managers;

/// <summary>
/// Settings of the tenant context and its staff members, managed by its tenant admins (tenant
/// rows are filtered on the context by ToriiDbContext). Members are added by email (an unknown
/// email creates the account). Safeguards: a tenant admin cannot remove, disable or remove
/// TENANT_ADMIN from their own membership, and the last active tenant admin cannot lose that
/// status (super admins are not counted). Removing or disabling a member only affects this
/// tenant: the account and its other memberships are untouched.
/// </summary>
public class TenantMemberManager(ToriiDbContext db, ITenantContext tenant, UserManager users) : ToriManager(db)
{
    private IQueryable<TenantMember> Live => _dbContext.TenantMembers.Where(m => !m.IsDeleted);

    private long TenantId => tenant.TenantId ?? throw new InvalidOperationException("No tenant context.");

    public async Task<TenantSettingsDto> GetSettingsAsync(CancellationToken ct = default)
    {
        var entity = await FindTenantAsync(ct);
        return new TenantSettingsDto(entity.Id, entity.Slug, entity.Name, tenant.Features.Order().ToList());
    }

    /// <summary>Renames the tenant (409 when another live tenant has the name).</summary>
    public async Task<TenantSettingsDto> UpdateSettingsAsync(UpdateTenantSettingsRequest request, long actorId, CancellationToken ct = default)
    {
        var entity = await FindTenantAsync(ct);
        var name = TenantManager.NormalizeName(request.Name);
        var lowered = name.ToLower();
        if (await _dbContext.Tenants.AnyAsync(t => !t.IsDeleted && t.Id != entity.Id && t.Name.ToLower() == lowered, ct))
            throw new ConflictException("An organization with this name already exists.");

        entity.Name = name;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedById = actorId;
        await _dbContext.SaveChangesAsync(ct);
        return new TenantSettingsDto(entity.Id, entity.Slug, entity.Name, tenant.Features.Order().ToList());
    }

    /// <summary>Staff members (disabled ones included), by name, filtered by name or email.</summary>
    public async Task<IReadOnlyList<TenantMemberDto>> ListAsync(string? search, CancellationToken ct = default)
    {
        var query = Live.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{EscapeLike(search.Trim())}%";
            query = query.Where(m => EF.Functions.ILike(m.User.Email, pattern, "\\")
                                  || EF.Functions.ILike(m.User.DisplayName, pattern, "\\"));
        }
        return await Project(query.OrderBy(m => m.User.DisplayName)).ToListAsync(ct);
    }

    public async Task<TenantMemberDto> GetAsync(long id, CancellationToken ct = default)
        => await Project(Live.AsNoTracking().Where(m => m.Id == id)).FirstOrDefaultAsync(ct)
           ?? throw NotFoundException.For("Member", id);

    /// <summary>
    /// Adds a staff member by email (R13): an existing account is linked, an unknown email
    /// creates one. 409 when already a member; 400 for a role whose feature is disabled.
    /// </summary>
    public async Task<TenantMemberDto> AddAsync(AddTenantMemberRequest request, long actorId, CancellationToken ct = default)
    {
        var roles = (request.Roles ?? []).ToHashSet();
        EnsureAssignable(roles, alreadyHeld: new HashSet<TenantRole>());

        await using var transaction = await _dbContext.Database.BeginTransactionAsync(ct);
        var user = await users.FindOrCreateAsync(request.Email, request.DisplayName, request.Password, actorId, ct);
        if (await Live.AnyAsync(m => m.UserId == user.Id, ct))
            throw new ConflictException("This person is already a member of the organization.");

        var member = new TenantMember
        {
            UserId = user.Id,
            CreatedById = actorId,
            UpdatedAt = null,
            Roles = roles.Select(r => new TenantMemberRole { Role = r }).ToList(),
        };
        _dbContext.TenantMembers.Add(member);
        await _dbContext.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return await GetAsync(member.Id, ct);
    }

    /// <summary>Enables / disables a member in this tenant and replaces their roles (R11, R14).</summary>
    public async Task<TenantMemberDto> UpdateAsync(long id, UpdateTenantMemberRequest request, long actorId, CancellationToken ct = default)
    {
        var member = await FindTrackedAsync(id, ct);
        var held = member.Roles.Select(r => r.Role).ToHashSet();
        var wanted = request.Roles.ToHashSet();
        EnsureAssignable(wanted, held);

        var losesAdmin = member.IsActive && held.Contains(TenantRole.TENANT_ADMIN)
                         && (!request.IsActive || !wanted.Contains(TenantRole.TENANT_ADMIN));
        if (losesAdmin)
            await EnsureCanLoseAdminAsync(member, actorId, ct);

        foreach (var removed in member.Roles.Where(r => !wanted.Contains(r.Role)).ToList())
            member.Roles.Remove(removed);
        foreach (var added in wanted.Where(r => !held.Contains(r)))
            member.Roles.Add(new TenantMemberRole { Role = added });

        member.IsActive = request.IsActive;
        member.UpdatedAt = DateTime.UtcNow;
        member.UpdatedById = actorId;
        await _dbContext.SaveChangesAsync(ct);

        return await GetAsync(id, ct);
    }

    /// <summary>Removes a member from this tenant (soft delete).</summary>
    public async Task RemoveAsync(long id, long actorId, CancellationToken ct = default)
    {
        var member = await FindTrackedAsync(id, ct);
        if (member.UserId == actorId)
            throw new ConflictException("You cannot remove yourself from the organization.");
        if (member.IsActive && member.Roles.Any(r => r.Role == TenantRole.TENANT_ADMIN))
            await EnsureCanLoseAdminAsync(member, actorId, ct);

        member.IsDeleted = true;
        member.IsActive = false;
        member.DeletedAt = DateTime.UtcNow;
        member.DeletedById = actorId;

        // R22: team members are staff members, so leaving the staff leaves the teams too.
        var teams = await _dbContext.Parties
            .Include(p => p.Members.Where(u => u.Id == member.UserId))
            .Where(p => p.TenantId == TenantId && p.Kind == PartyKind.TEAM && p.Members.Any(u => u.Id == member.UserId))
            .ToListAsync(ct);
        foreach (var team in teams)
            team.Members.Clear();

        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>A role can only be newly assigned while its feature is enabled (400).</summary>
    private void EnsureAssignable(IReadOnlySet<TenantRole> wanted, IReadOnlySet<TenantRole> alreadyHeld)
    {
        var unavailable = wanted
            .Where(r => !alreadyHeld.Contains(r) && !TenantRoles.IsAvailable(r, tenant.Features))
            .ToList();
        if (unavailable.Count > 0)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["roles"] = unavailable
                    .Select(r => $"The {r} role needs the {TenantRoles.RequiredFeature(r)} feature, which is not enabled.")
                    .ToArray(),
            });
    }

    /// <summary>The actor keeps their own TENANT_ADMIN role, and at least one active tenant admin remains.</summary>
    private async Task EnsureCanLoseAdminAsync(TenantMember member, long actorId, CancellationToken ct)
    {
        if (member.UserId == actorId)
            throw new ConflictException("You cannot disable your own membership or remove your own administrator role.");

        var otherAdmins = await Live.AnyAsync(m =>
            m.Id != member.Id && m.IsActive && m.User.IsActive && !m.User.IsDeleted
            && m.Roles.Any(r => r.Role == TenantRole.TENANT_ADMIN), ct);
        if (!otherAdmins)
            throw new ConflictException("At least one active administrator must remain in the organization.");
    }

    private static IQueryable<TenantMemberDto> Project(IQueryable<TenantMember> query) => query
        .Select(m => new TenantMemberDto(
            m.Id,
            new UserRefDto(m.User.Id, m.User.DisplayName, m.User.AvatarUrl),
            m.User.Email,
            m.IsActive,
            m.Roles.Select(r => r.Role).OrderBy(r => r).ToList(),
            m.User.Parties
                .Where(p => p.TenantId == m.TenantId && p.Kind == PartyKind.TEAM && !p.IsDeleted)
                .OrderBy(p => p.Name)
                .Select(p => new PartyRefDto(p.Id, p.Name, p.Kind, p.TenantId, p.Tenant.Name))
                .ToList(),
            m.CreatedAt));

    private async Task<TenantMember> FindTrackedAsync(long id, CancellationToken ct)
        => await Live.Include(m => m.Roles).FirstOrDefaultAsync(m => m.Id == id, ct)
           ?? throw NotFoundException.For("Member", id);

    private async Task<Tenant> FindTenantAsync(CancellationToken ct)
        => await _dbContext.Tenants.FirstOrDefaultAsync(t => t.Id == TenantId && !t.IsDeleted, ct)
           ?? throw NotFoundException.For("Organization", TenantId);

    /// <summary>Escapes LIKE wildcards typed by the user.</summary>
    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
