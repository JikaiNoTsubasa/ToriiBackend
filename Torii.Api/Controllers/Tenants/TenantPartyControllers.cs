using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Controllers.Tenants;

/// <summary>Internal teams of a tenant; members are its active staff members (tenant admins).</summary>
[Authorize]
[RequireStaff]
[RequireTenantRole(TenantRole.TENANT_ADMIN)]
[Route("api/t/{tenant}/settings/teams")]
public class TenantTeamController(PartyManager parties) : ToriController
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PartyListItemDto>>> List(CancellationToken ct)
        => Ok(await parties.ListAsync(PartyKind.TEAM, ct));

    [HttpGet("{id:long}")]
    public async Task<ActionResult<PartyDetailDto>> Get(long id, CancellationToken ct)
        => Ok(await parties.GetAsync(PartyKind.TEAM, id, ct));

    [HttpPost]
    public async Task<ActionResult<PartyDetailDto>> Create(PartyUpsertRequest request, CancellationToken ct)
    {
        var created = await parties.CreateAsync(PartyKind.TEAM, request, CurrentUserId, ct);
        return CreatedAtAction(nameof(Get), new { tenant = CurrentTenant.Slug, id = created.Id }, created);
    }

    [HttpPut("{id:long}")]
    public async Task<ActionResult<PartyDetailDto>> Rename(long id, PartyUpsertRequest request, CancellationToken ct)
        => Ok(await parties.RenameAsync(PartyKind.TEAM, id, request, CurrentUserId, ct));

    /// <summary>Deletes the team (409 while edges use it, or for the last team).</summary>
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await parties.DeleteAsync(PartyKind.TEAM, id, CurrentUserId, ct);
        return NoContent();
    }

    [HttpPost("{id:long}/members")]
    public async Task<ActionResult<PartyDetailDto>> AddMember(long id, AddTeamMemberRequest request, CancellationToken ct)
        => Ok(await parties.AddTeamMemberAsync(id, request, ct));

    [HttpDelete("{id:long}/members/{userId:long}")]
    public async Task<ActionResult<PartyDetailDto>> RemoveMember(long id, long userId, CancellationToken ct)
        => Ok(await parties.RemoveMemberAsync(PartyKind.TEAM, id, userId, ct));
}

/// <summary>Customers of a tenant (its portal); members are portal users added by email (tenant admins).</summary>
[Authorize]
[RequireStaff]
[RequireTenantRole(TenantRole.TENANT_ADMIN)]
[Route("api/t/{tenant}/settings/customers")]
public class TenantCustomerController(PartyManager parties) : ToriController
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PartyListItemDto>>> List(CancellationToken ct)
        => Ok(await parties.ListAsync(PartyKind.CUSTOMER, ct));

    [HttpGet("{id:long}")]
    public async Task<ActionResult<PartyDetailDto>> Get(long id, CancellationToken ct)
        => Ok(await parties.GetAsync(PartyKind.CUSTOMER, id, ct));

    [HttpPost]
    public async Task<ActionResult<PartyDetailDto>> Create(PartyUpsertRequest request, CancellationToken ct)
    {
        var created = await parties.CreateAsync(PartyKind.CUSTOMER, request, CurrentUserId, ct);
        return CreatedAtAction(nameof(Get), new { tenant = CurrentTenant.Slug, id = created.Id }, created);
    }

    [HttpPut("{id:long}")]
    public async Task<ActionResult<PartyDetailDto>> Rename(long id, PartyUpsertRequest request, CancellationToken ct)
        => Ok(await parties.RenameAsync(PartyKind.CUSTOMER, id, request, CurrentUserId, ct));

    /// <summary>Deletes the customer (409 while edges use it).</summary>
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await parties.DeleteAsync(PartyKind.CUSTOMER, id, CurrentUserId, ct);
        return NoContent();
    }

    /// <summary>Adds a portal user by email (an unknown email creates the account).</summary>
    [HttpPost("{id:long}/members")]
    public async Task<ActionResult<PartyDetailDto>> AddMember(long id, AddCustomerMemberRequest request, CancellationToken ct)
        => Ok(await parties.AddCustomerMemberAsync(id, request, CurrentUserId, ct));

    [HttpDelete("{id:long}/members/{userId:long}")]
    public async Task<ActionResult<PartyDetailDto>> RemoveMember(long id, long userId, CancellationToken ct)
        => Ok(await parties.RemoveMemberAsync(PartyKind.CUSTOMER, id, userId, ct));
}

/// <summary>
/// Ticket edges touching a tenant: its own ones are managed here (tenant admins), the
/// cross-tenant ones are listed read-only (managed by the platform).
/// </summary>
[Authorize]
[RequireStaff]
[RequireTenantRole(TenantRole.TENANT_ADMIN)]
[RequireFeature(Feature.TICKETS)]
[Route("api/t/{tenant}/settings/edges")]
public class TenantEdgeController(TicketEdgeManager edges) : ToriController
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<TicketEdgeDto>>> List(CancellationToken ct)
        => Ok(await edges.ListForTenantAsync(CurrentTenant.TenantId!.Value, ct));

    /// <summary>Creates an edge between two parties of the tenant (400 when one is foreign).</summary>
    [HttpPost]
    public async Task<ActionResult<TicketEdgeDto>> Create(TicketEdgeCreateRequest request, CancellationToken ct)
        => Ok(await edges.CreateForTenantAsync(CurrentTenant.TenantId!.Value, request, CurrentUserId, ct));

    /// <summary>Enables / disables an edge of the tenant (403 on a cross-tenant edge).</summary>
    [HttpPut("{id:long}")]
    public async Task<ActionResult<TicketEdgeDto>> Update(long id, TicketEdgeUpdateRequest request, CancellationToken ct)
        => Ok(await edges.UpdateForTenantAsync(CurrentTenant.TenantId!.Value, id, request, CurrentUserId, ct));

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await edges.DeleteForTenantAsync(CurrentTenant.TenantId!.Value, id, CurrentUserId, ct);
        return NoContent();
    }
}
