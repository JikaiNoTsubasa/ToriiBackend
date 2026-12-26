using Microsoft.EntityFrameworkCore;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;

namespace Torii.Api.Managers;

/// <summary>
/// Tasks created from tickets (R34). A root task can be linked to one ticket visible in the tenant
/// context, in any project of the tenant the user sees; a ticket has at most one live task per
/// tenant (tasks are tenant-filtered, so another tenant sharing the ticket can link its own).
/// Tickets are identified by the tenant's number.
/// </summary>
public partial class TaskManager
{
    /// <summary>Task side of a ticket the user sees (404 otherwise): the linked task, or where one can be created.</summary>
    public async Task<TicketTaskLinkDto> GetTicketLinkAsync(string ticketNumber, CancellationToken ct = default)
    {
        var ticketId = await tickets.FindVisibleIdAsync(ticketNumber, ct);

        var linked = await _dbContext.ProjectTasks
            .AsNoTracking()
            .Where(t => t.TicketId == ticketId && !t.IsDeleted)
            .Select(t => new
            {
                t.ProjectId,
                Dto = new TicketLinkedTaskDto(t.Project.Code, t.Project.Name, t.Code, t.Title, t.Status),
            })
            .FirstOrDefaultAsync(ct);

        if (linked is not null)
        {
            var visible = await projects.QueryVisible().AnyAsync(p => p.Id == linked.ProjectId, ct);
            return new TicketTaskLinkDto(visible ? linked.Dto : null, HasTask: true, Projects: []);
        }

        var eligible = await projects.QueryVisible()
            .AsNoTracking()
            .OrderBy(p => p.Name)
            .Select(p => new TicketTaskProjectDto(p.Code, p.Name, p.Customer == null ? null : p.Customer.Name))
            .ToListAsync(ct);
        return new TicketTaskLinkDto(null, HasTask: false, eligible);
    }

    /// <summary>
    /// Checks that a new task can be linked to the ticket and returns its id: the user sees the
    /// ticket in the tenant (404), no live task of the tenant is linked to it yet (409).
    /// </summary>
    private async Task<long> EnsureTicketLinkableAsync(string ticketNumber, CancellationToken ct)
    {
        var ticketId = await tickets.FindVisibleIdAsync(ticketNumber, ct);
        if (await _dbContext.ProjectTasks.AnyAsync(t => t.TicketId == ticketId && !t.IsDeleted, ct))
            throw new ConflictException($"A task already exists for ticket {ticketNumber}.");
        return ticketId;
    }

    /// <summary>The ticket of a task (its number in the tenant), when the user sees it (null otherwise).</summary>
    private async Task<TaskTicketDto?> VisibleTicketAsync(long ticketId, CancellationToken ct)
    {
        var tenantId = tenant.TenantId;
        return await tickets.QueryVisible()
            .Where(t => t.Id == ticketId)
            .Select(t => new TaskTicketDto(
                t.TenantTickets.Where(tt => tt.TenantId == tenantId).Select(tt => tt.Number).FirstOrDefault() ?? "",
                t.Title))
            .FirstOrDefaultAsync(ct);
    }
}
