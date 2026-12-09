using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;

namespace Torii.Api.Controllers;

/// <summary>
/// Task side of a ticket. The task itself is created with <c>POST /api/projects/{code}/tasks</c>
/// and a <c>ticketNumber</c>.
/// </summary>
[Authorize]
[Route("api/tickets/{number}/task")]
public class TicketTaskController(TaskManager tasks) : ToriController
{
    /// <summary>The linked task (when visible), or the projects where one can be created.</summary>
    [HttpGet]
    public async Task<ActionResult<TicketTaskLinkDto>> Get(string number, CancellationToken ct)
        => Ok(await tasks.GetTicketLinkAsync(number, CurrentUserId, ct));
}
