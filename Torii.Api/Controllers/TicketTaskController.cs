using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Controllers;

/// <summary>
/// Task side of a ticket. The task itself is created with <c>POST /api/projects/{code}/tasks</c>
/// and a <c>ticketNumber</c>.
/// </summary>
[Authorize]
[RequireFeature(Feature.TICKETS)]
[Route("api/t/{tenant}/tickets/{number}/task")]
public class TicketTaskController(TaskManager tasks) : ToriController
{
    /// <summary>The linked task (when visible), or the projects where one can be created.</summary>
    [HttpGet]
    public async Task<ActionResult<TicketTaskLinkDto>> Get(string number, CancellationToken ct)
        => Ok(await tasks.GetTicketLinkAsync(number, CurrentUserId, ct));
}
