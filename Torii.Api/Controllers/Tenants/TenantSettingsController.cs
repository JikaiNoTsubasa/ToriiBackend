using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Controllers.Tenants;

/// <summary>Settings of a tenant and its staff members (tenant admins and super admins).</summary>
[Authorize]
[RequireStaff]
[RequireTenantRole(TenantRole.TENANT_ADMIN)]
[Route("api/t/{tenant}/settings")]
public class TenantSettingsController(TenantMemberManager members) : ToriController
{
    [HttpGet]
    public async Task<ActionResult<TenantSettingsDto>> Get(CancellationToken ct)
        => Ok(await members.GetSettingsAsync(ct));

    [HttpPut]
    public async Task<ActionResult<TenantSettingsDto>> Update(UpdateTenantSettingsRequest request, CancellationToken ct)
        => Ok(await members.UpdateSettingsAsync(request, CurrentUserId, ct));

    /// <summary>Staff members (disabled ones included); <c>search</c> matches the name or the email.</summary>
    [HttpGet("members")]
    public async Task<ActionResult<IReadOnlyList<TenantMemberDto>>> ListMembers([FromQuery] string? search, CancellationToken ct)
        => Ok(await members.ListAsync(search, ct));

    [HttpGet("members/{id:long}")]
    public async Task<ActionResult<TenantMemberDto>> GetMember(long id, CancellationToken ct)
        => Ok(await members.GetAsync(id, ct));

    /// <summary>Adds a member by email (an unknown email creates the account).</summary>
    [HttpPost("members")]
    public async Task<ActionResult<TenantMemberDto>> AddMember(AddTenantMemberRequest request, CancellationToken ct)
    {
        var created = await members.AddAsync(request, CurrentUserId, ct);
        return CreatedAtAction(nameof(GetMember), new { tenant = CurrentTenant.Slug, id = created.Id }, created);
    }

    [HttpPut("members/{id:long}")]
    public async Task<ActionResult<TenantMemberDto>> UpdateMember(long id, UpdateTenantMemberRequest request, CancellationToken ct)
        => Ok(await members.UpdateAsync(id, request, CurrentUserId, ct));

    [HttpDelete("members/{id:long}")]
    public async Task<IActionResult> RemoveMember(long id, CancellationToken ct)
    {
        await members.RemoveAsync(id, CurrentUserId, ct);
        return NoContent();
    }
}
