using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;

namespace Torii.Api.Controllers.Platform;

/// <summary>Tenants (organizations) and their features, managed by super admins.</summary>
[Authorize(Roles = PlatformRoles.SuperAdmin)]
[Route("api/platform/tenants")]
public class PlatformTenantController(TenantManager tenants) : ToriController
{
    /// <summary>Live tenants by name; <c>search</c> matches the name or the slug.</summary>
    [HttpGet]
    public async Task<ActionResult<PagedResult<TenantDto>>> List(
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = TenantManager.DefaultPageSize,
        CancellationToken ct = default)
        => Ok(await tenants.ListAsync(search, page, pageSize, ct));

    [HttpGet("{id:long}")]
    public async Task<ActionResult<TenantDto>> Get(long id, CancellationToken ct)
        => Ok(await tenants.GetAsync(id, ct));

    /// <summary>Creates a tenant with its features and, optionally, its first tenant admin.</summary>
    [HttpPost]
    public async Task<ActionResult<TenantDto>> Create(CreateTenantRequest request, CancellationToken ct)
    {
        var created = await tenants.CreateAsync(request, CurrentUserId, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:long}")]
    public async Task<ActionResult<TenantDto>> Update(long id, UpdateTenantRequest request, CancellationToken ct)
        => Ok(await tenants.UpdateAsync(id, request, CurrentUserId, ct));

    [HttpPut("{id:long}/features")]
    public async Task<ActionResult<TenantDto>> UpdateFeatures(long id, UpdateTenantFeaturesRequest request, CancellationToken ct)
        => Ok(await tenants.UpdateFeaturesAsync(id, request, CurrentUserId, ct));

    /// <summary>Live teams and customers of the tenant (to pick the parties of a cross-tenant edge).</summary>
    [HttpGet("{id:long}/parties")]
    public async Task<ActionResult<IReadOnlyList<PartyRefDto>>> Parties(long id, CancellationToken ct)
        => Ok(await tenants.ListPartiesAsync(id, ct));

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await tenants.DeleteAsync(id, CurrentUserId, ct);
        return NoContent();
    }
}
