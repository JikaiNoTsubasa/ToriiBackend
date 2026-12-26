using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Managers;

/// <summary>
/// Teams and customers of the tenant context, managed by its tenant admins (R21–R24). Parties are
/// not tenant-filtered by EF (see <see cref="Party"/>): every query here filters on the context's
/// tenant. Names are unique per tenant and kind among live parties. Team members must be active
/// staff members; customer members are portal users added by email (an unknown email creates the
/// account). Deletion is a soft delete, refused while a live edge uses the party; the last live
/// team of a tenant cannot be deleted.
/// </summary>
public class PartyManager(ToriiDbContext db, ITenantContext tenant, UserManager users) : ToriManager(db)
{
    private long TenantId => tenant.TenantId ?? throw new InvalidOperationException("No tenant context.");

    private IQueryable<Party> Live(PartyKind kind)
        => _dbContext.Parties.Where(p => p.TenantId == TenantId && p.Kind == kind && !p.IsDeleted);

    public async Task<IReadOnlyList<PartyListItemDto>> ListAsync(PartyKind kind, CancellationToken ct = default)
        => await Live(kind)
            .AsNoTracking()
            .OrderBy(p => p.Name)
            .Select(p => new PartyListItemDto(p.Id, p.Name, p.Members.Count(u => !u.IsDeleted), p.CreatedAt))
            .ToListAsync(ct);

    public async Task<PartyDetailDto> GetAsync(PartyKind kind, long id, CancellationToken ct = default)
        => await Live(kind)
               .AsNoTracking()
               .Where(p => p.Id == id)
               .Select(p => new PartyDetailDto(
                   p.Id,
                   p.Name,
                   p.Kind,
                   p.CreatedAt,
                   p.UpdatedAt,
                   p.Members
                       .Where(u => !u.IsDeleted)
                       .OrderBy(u => u.DisplayName)
                       .Select(u => new PartyMemberDto(new UserRefDto(u.Id, u.DisplayName, u.AvatarUrl), u.Email, u.IsActive))
                       .ToList()))
               .FirstOrDefaultAsync(ct)
           ?? throw NotFoundException.For(Label(kind), id);

    public async Task<PartyDetailDto> CreateAsync(PartyKind kind, PartyUpsertRequest request, long actorId, CancellationToken ct = default)
    {
        var name = NormalizeName(request.Name);
        await EnsureNameAvailableAsync(kind, name, excludedId: null, ct);

        Party party = kind == PartyKind.TEAM ? new Team() : new Customer();
        party.TenantId = TenantId;
        party.Name = name;
        party.CreatedById = actorId;
        party.UpdatedAt = null;
        _dbContext.Parties.Add(party);
        await _dbContext.SaveChangesAsync(ct);

        return await GetAsync(kind, party.Id, ct);
    }

    public async Task<PartyDetailDto> RenameAsync(PartyKind kind, long id, PartyUpsertRequest request, long actorId, CancellationToken ct = default)
    {
        var party = await FindTrackedAsync(kind, id, ct);
        var name = NormalizeName(request.Name);
        if (!string.Equals(name, party.Name, StringComparison.OrdinalIgnoreCase))
            await EnsureNameAvailableAsync(kind, name, excludedId: id, ct);

        party.Name = name;
        party.UpdatedAt = DateTime.UtcNow;
        party.UpdatedById = actorId;
        await _dbContext.SaveChangesAsync(ct);
        return await GetAsync(kind, id, ct);
    }

    /// <summary>Soft delete (R24): 409 while a live edge uses the party, or for the last live team.</summary>
    public async Task DeleteAsync(PartyKind kind, long id, long actorId, CancellationToken ct = default)
    {
        var party = await FindTrackedAsync(kind, id, ct);
        if (await _dbContext.TicketEdges.AnyAsync(e => !e.IsDeleted && (e.SourcePartyId == id || e.TargetPartyId == id), ct))
            throw new ConflictException("This party is used by ticket edges: delete its edges first.");
        if (kind == PartyKind.TEAM && !await Live(kind).AnyAsync(p => p.Id != id, ct))
            throw new ConflictException("An organization needs at least one team.");

        party.IsDeleted = true;
        party.DeletedAt = DateTime.UtcNow;
        party.DeletedById = actorId;
        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>Adds an active staff member of the tenant to a team (400 otherwise, 409 when already a member).</summary>
    public async Task<PartyDetailDto> AddTeamMemberAsync(long id, AddTeamMemberRequest request, CancellationToken ct = default)
    {
        var team = await FindTrackedAsync(PartyKind.TEAM, id, ct);
        var isStaff = await _dbContext.TenantMembers.AnyAsync(m =>
            m.UserId == request.UserId && m.IsActive && !m.IsDeleted && m.User.IsActive && !m.User.IsDeleted, ct);
        if (!isStaff)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["userId"] = ["Only active members of the organization can join a team."],
            });

        await AddMemberAsync(team, await _dbContext.Users.FirstAsync(u => u.Id == request.UserId, ct), ct);
        return await GetAsync(PartyKind.TEAM, id, ct);
    }

    /// <summary>Adds a portal user to a customer by email (R13; 409 when already a member).</summary>
    public async Task<PartyDetailDto> AddCustomerMemberAsync(
        long id, AddCustomerMemberRequest request, long actorId, CancellationToken ct = default)
    {
        var customer = await FindTrackedAsync(PartyKind.CUSTOMER, id, ct);
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(ct);
        var user = await users.FindOrCreateAsync(request.Email, request.DisplayName, request.Password, actorId, ct);
        await AddMemberAsync(customer, user, ct);
        await transaction.CommitAsync(ct);
        return await GetAsync(PartyKind.CUSTOMER, id, ct);
    }

    public async Task<PartyDetailDto> RemoveMemberAsync(PartyKind kind, long id, long userId, CancellationToken ct = default)
    {
        var party = await FindTrackedAsync(kind, id, ct);
        var member = party.Members.FirstOrDefault(u => u.Id == userId)
                     ?? throw NotFoundException.For("Member", userId);
        party.Members.Remove(member);
        await _dbContext.SaveChangesAsync(ct);
        return await GetAsync(kind, id, ct);
    }

    private async Task AddMemberAsync(Party party, User user, CancellationToken ct)
    {
        if (party.Members.Any(u => u.Id == user.Id))
            throw new ConflictException("This person is already a member.");
        party.Members.Add(user);
        await _dbContext.SaveChangesAsync(ct);
    }

    private async Task<Party> FindTrackedAsync(PartyKind kind, long id, CancellationToken ct)
        => await Live(kind).Include(p => p.Members).FirstOrDefaultAsync(p => p.Id == id, ct)
           ?? throw NotFoundException.For(Label(kind), id);

    private async Task EnsureNameAvailableAsync(PartyKind kind, string name, long? excludedId, CancellationToken ct)
    {
        var lowered = name.ToLower();
        if (await Live(kind).AnyAsync(p => p.Name.ToLower() == lowered && p.Id != excludedId, ct))
            throw new ConflictException($"A {Label(kind).ToLowerInvariant()} with this name already exists.");
    }

    private static string Label(PartyKind kind) => kind == PartyKind.TEAM ? "Team" : "Customer";

    private static string NormalizeName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length > 0
            ? trimmed
            : throw new ValidationException(new Dictionary<string, string[]> { ["name"] = ["Name is required."] });
    }
}
