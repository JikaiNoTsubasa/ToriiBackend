using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Managers;

/// <summary>
/// Ticket routing: edges stating which party may send tickets to which other party (R26).
/// An intra-tenant edge (both parties in one tenant) is managed by that tenant's admins; a
/// cross-tenant edge by super admins only. Deletion is a soft delete. An edge only allows sending
/// while both parties are live and both tenants are live, active and have TICKETS enabled (R8).
/// </summary>
public class TicketEdgeManager(ToriiDbContext db) : ToriManager(db)
{
    /// <summary>Live edges (not deleted, both parties still present).</summary>
    private IQueryable<TicketEdge> Live => _dbContext.TicketEdges.Where(e =>
        !e.IsDeleted && !e.SourceParty.IsDeleted && !e.TargetParty.IsDeleted);

    /// <summary>Edges that currently allow sending tickets (see the class summary).</summary>
    public IQueryable<TicketEdge> QuerySendable() => Live.Where(e =>
        e.IsActive &&
        e.SourceParty.Tenant.IsActive && !e.SourceParty.Tenant.IsDeleted &&
        e.SourceParty.Tenant.Features.Any(f => f.Feature == Feature.TICKETS) &&
        e.TargetParty.Tenant.IsActive && !e.TargetParty.Tenant.IsDeleted &&
        e.TargetParty.Tenant.Features.Any(f => f.Feature == Feature.TICKETS));

    /// <summary>Whether <paramref name="sourcePartyId"/> may send tickets to <paramref name="targetPartyId"/>.</summary>
    public Task<bool> CanSendAsync(long sourcePartyId, long targetPartyId, CancellationToken ct = default)
        => QuerySendable().AnyAsync(e => e.SourcePartyId == sourcePartyId && e.TargetPartyId == targetPartyId, ct);

    // --- Tenant settings (intra-tenant edges; cross-tenant ones listed read-only) ---

    /// <summary>Edges touching the tenant: its own ones and the cross-tenant ones involving one of its parties.</summary>
    public async Task<IReadOnlyList<TicketEdgeDto>> ListForTenantAsync(long tenantId, CancellationToken ct = default)
        => await Project(Live.Where(e => e.SourceParty.TenantId == tenantId || e.TargetParty.TenantId == tenantId))
            .ToListAsync(ct);

    /// <summary>Creates an edge between two live parties of the tenant (400 when one is foreign).</summary>
    public async Task<TicketEdgeDto> CreateForTenantAsync(
        long tenantId, TicketEdgeCreateRequest request, long actorId, CancellationToken ct = default)
    {
        var (source, target) = await LoadPairAsync(request, ct);
        if (source.TenantId != tenantId || target.TenantId != tenantId)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["targetPartyId"] = ["Both parties must belong to this organization: edges with other organizations are managed by the platform."],
            });
        return await CreateAsync(source, target, actorId, ct);
    }

    public Task<TicketEdgeDto> UpdateForTenantAsync(
        long tenantId, long id, TicketEdgeUpdateRequest request, long actorId, CancellationToken ct = default)
        => UpdateAsync(id, request, actorId, edge => EnsureTenantEdge(edge, tenantId), ct);

    public Task DeleteForTenantAsync(long tenantId, long id, long actorId, CancellationToken ct = default)
        => DeleteAsync(id, actorId, edge => EnsureTenantEdge(edge, tenantId), ct);

    // --- Platform (cross-tenant edges, super admins) ---

    /// <summary>Cross-tenant edges, optionally those touching <paramref name="tenantId"/>.</summary>
    public async Task<IReadOnlyList<TicketEdgeDto>> ListCrossTenantAsync(long? tenantId, CancellationToken ct = default)
    {
        var query = Live.Where(e => e.SourceParty.TenantId != e.TargetParty.TenantId);
        if (tenantId is { } id)
            query = query.Where(e => e.SourceParty.TenantId == id || e.TargetParty.TenantId == id);
        return await Project(query).ToListAsync(ct);
    }

    /// <summary>Creates a cross-tenant edge (400 when both parties are in the same tenant).</summary>
    public async Task<TicketEdgeDto> CreateCrossTenantAsync(TicketEdgeCreateRequest request, long actorId, CancellationToken ct = default)
    {
        var (source, target) = await LoadPairAsync(request, ct);
        if (source.TenantId == target.TenantId)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["targetPartyId"] = ["Both parties belong to the same organization: its administrators manage this edge."],
            });
        return await CreateAsync(source, target, actorId, ct);
    }

    public Task<TicketEdgeDto> UpdateCrossTenantAsync(long id, TicketEdgeUpdateRequest request, long actorId, CancellationToken ct = default)
        => UpdateAsync(id, request, actorId, EnsureCrossTenantEdge, ct);

    public Task DeleteCrossTenantAsync(long id, long actorId, CancellationToken ct = default)
        => DeleteAsync(id, actorId, EnsureCrossTenantEdge, ct);

    // --- Shared ---

    private sealed record PartyInfo(long Id, long TenantId, bool TenantCanReceive);

    private async Task<(PartyInfo Source, PartyInfo Target)> LoadPairAsync(TicketEdgeCreateRequest request, CancellationToken ct)
    {
        if (request.SourcePartyId == request.TargetPartyId)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["targetPartyId"] = ["The target must differ from the source."],
            });

        var parties = await _dbContext.Parties
            .AsNoTracking()
            .Where(p => !p.IsDeleted && (p.Id == request.SourcePartyId || p.Id == request.TargetPartyId))
            .Select(p => new PartyInfo(
                p.Id,
                p.TenantId,
                p.Tenant.IsActive && !p.Tenant.IsDeleted && p.Tenant.Features.Any(f => f.Feature == Feature.TICKETS)))
            .ToListAsync(ct);
        var source = parties.FirstOrDefault(p => p.Id == request.SourcePartyId)
                     ?? throw NotFoundException.For("Party", request.SourcePartyId);
        var target = parties.FirstOrDefault(p => p.Id == request.TargetPartyId)
                     ?? throw NotFoundException.For("Party", request.TargetPartyId);
        if (!source.TenantCanReceive || !target.TenantCanReceive)
            throw new ConflictException("Both organizations must be active and have the TICKETS feature enabled.");
        return (source, target);
    }

    private async Task<TicketEdgeDto> CreateAsync(PartyInfo source, PartyInfo target, long actorId, CancellationToken ct)
    {
        var duplicate = await _dbContext.TicketEdges.AnyAsync(e =>
            !e.IsDeleted && e.SourcePartyId == source.Id && e.TargetPartyId == target.Id, ct);
        if (duplicate)
            throw new ConflictException("An edge already exists between these parties in this direction.");

        var edge = new TicketEdge
        {
            SourcePartyId = source.Id,
            TargetPartyId = target.Id,
            CreatedById = actorId,
            UpdatedAt = null,
        };
        _dbContext.TicketEdges.Add(edge);
        await _dbContext.SaveChangesAsync(ct);
        return await GetDtoAsync(edge.Id, ct);
    }

    private async Task<TicketEdgeDto> UpdateAsync(
        long id, TicketEdgeUpdateRequest request, long actorId, Action<EdgeScope> ensure, CancellationToken ct)
    {
        var edge = await FindTrackedAsync(id, ensure, ct);
        edge.IsActive = request.IsActive;
        edge.UpdatedAt = DateTime.UtcNow;
        edge.UpdatedById = actorId;
        await _dbContext.SaveChangesAsync(ct);
        return await GetDtoAsync(id, ct);
    }

    private async Task DeleteAsync(long id, long actorId, Action<EdgeScope> ensure, CancellationToken ct)
    {
        var edge = await FindTrackedAsync(id, ensure, ct);
        edge.IsDeleted = true;
        edge.DeletedAt = DateTime.UtcNow;
        edge.DeletedById = actorId;
        await _dbContext.SaveChangesAsync(ct);
    }

    private sealed record EdgeScope(long SourceTenantId, long TargetTenantId);

    /// <summary>The edge belongs to the tenant (404 when it does not touch it, 403 when it crosses tenants).</summary>
    private static void EnsureTenantEdge(EdgeScope edge, long tenantId)
    {
        if (edge.SourceTenantId != tenantId && edge.TargetTenantId != tenantId)
            throw new NotFoundException("Ticket edge was not found.");
        if (edge.SourceTenantId != edge.TargetTenantId)
            throw new ForbiddenException("Edges with other organizations are managed by the platform.");
    }

    private static void EnsureCrossTenantEdge(EdgeScope edge)
    {
        if (edge.SourceTenantId == edge.TargetTenantId)
            throw new ForbiddenException("This edge is internal to an organization: its administrators manage it.");
    }

    private async Task<TicketEdge> FindTrackedAsync(long id, Action<EdgeScope> ensure, CancellationToken ct)
    {
        var scope = await Live
                        .Where(e => e.Id == id)
                        .Select(e => new EdgeScope(e.SourceParty.TenantId, e.TargetParty.TenantId))
                        .FirstOrDefaultAsync(ct)
                    ?? throw NotFoundException.For("Ticket edge", id);
        ensure(scope);
        return await _dbContext.TicketEdges.FirstAsync(e => e.Id == id, ct);
    }

    private Task<TicketEdgeDto> GetDtoAsync(long id, CancellationToken ct)
        => Project(_dbContext.TicketEdges.Where(e => e.Id == id)).FirstAsync(ct);

    private static IQueryable<TicketEdgeDto> Project(IQueryable<TicketEdge> query) => query
        .AsNoTracking()
        .OrderBy(e => e.SourceParty.Tenant.Name).ThenBy(e => e.SourceParty.Name).ThenBy(e => e.TargetParty.Name)
        .Select(e => new TicketEdgeDto(
            e.Id,
            new PartyRefDto(e.SourceParty.Id, e.SourceParty.Name, e.SourceParty.Kind, e.SourceParty.TenantId, e.SourceParty.Tenant.Name),
            new PartyRefDto(e.TargetParty.Id, e.TargetParty.Name, e.TargetParty.Kind, e.TargetParty.TenantId, e.TargetParty.Tenant.Name),
            e.SourceParty.TenantId != e.TargetParty.TenantId,
            e.IsActive,
            e.CreatedAt,
            e.UpdatedAt));

    /// <summary>Party reference projection, shared by the ticket module.</summary>
    public static readonly Expression<Func<Party, PartyRefDto>> ToPartyRef =
        p => new PartyRefDto(p.Id, p.Name, p.Kind, p.TenantId, p.Tenant.Name);
}
