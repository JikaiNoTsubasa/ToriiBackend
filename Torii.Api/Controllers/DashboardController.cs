using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Controllers;

/// <summary>Home dashboard of the signed-in user in a tenant (over the channels they can see).</summary>
[Authorize]
[RequireFeature(Feature.TICKETS)]
[Route("api/t/{tenant}/dashboard")]
public class DashboardController(TicketManager tickets) : ToriController
{
    [HttpGet]
    public async Task<ActionResult<DashboardDto>> Get(CancellationToken ct)
        => Ok(await tickets.GetDashboardAsync(ct));
}
