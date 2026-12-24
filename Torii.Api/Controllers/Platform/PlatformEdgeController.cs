using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;

namespace Torii.Api.Controllers.Platform;

/// <summary>Cross-tenant ticket edges (parties of two different tenants), managed by super admins (R26).</summary>
[Authorize(Roles = PlatformRoles.SuperAdmin)]
[Route("api/platform/edges")]
public class PlatformEdgeController(TicketEdgeManager edges) : ToriController
{
    /// <summary>Cross-tenant edges; <c>tenantId</c> keeps those touching one tenant.</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<TicketEdgeDto>>> List([FromQuery] long? tenantId, CancellationToken ct)
        => Ok(await edges.ListCrossTenantAsync(tenantId, ct));

    /// <summary>Creates a cross-tenant edge (400 when both parties are in the same tenant).</summary>
    [HttpPost]
    public async Task<ActionResult<TicketEdgeDto>> Create(TicketEdgeCreateRequest request, CancellationToken ct)
        => Ok(await edges.CreateCrossTenantAsync(request, CurrentUserId, ct));

    [HttpPut("{id:long}")]
    public async Task<ActionResult<TicketEdgeDto>> Update(long id, TicketEdgeUpdateRequest request, CancellationToken ct)
        => Ok(await edges.UpdateCrossTenantAsync(id, request, CurrentUserId, ct));

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await edges.DeleteCrossTenantAsync(id, CurrentUserId, ct);
        return NoContent();
    }
}
