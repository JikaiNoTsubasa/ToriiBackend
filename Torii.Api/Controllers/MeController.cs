using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;

namespace Torii.Api.Controllers;

/// <summary>The signed-in user and the tenants they can reach (called by the frontend at startup).</summary>
[Authorize]
[Route("api/me")]
public class MeController(TenantManager tenants) : ToriController
{
    [HttpGet]
    public async Task<ActionResult<MeDto>> Get(CancellationToken ct)
        => Ok(await tenants.GetMeAsync(CurrentUserId, ct));
}
