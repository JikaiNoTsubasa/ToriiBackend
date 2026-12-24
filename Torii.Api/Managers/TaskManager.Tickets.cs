using Microsoft.EntityFrameworkCore;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;

namespace Torii.Api.Managers;

/// <summary>
/// Tasks created from tickets. A root task can be linked to one ticket, and a ticket to at most
/// one live task. The task is created in a project the user sees, whose customer takes part in
/// the ticket (an exchange channel, not an internal thread). Each side only shows the link when
/// the user sees the other side. Tickets are identified by the tenant context's number.
/// </summary>
public partial class TaskManager
{
    /// <summary>Task side of a ticket the user sees (404 otherwise): the linked task, or where one can be created.</summary>
    public async Task<TicketTaskLinkDto> GetTicketLinkAsync(string ticketNumber, long userId, CancellationToken ct = default)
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
            var visible = await projects.QueryVisibleTo(userId).AnyAsync(p => p.Id == linked.ProjectId, ct);
            return new TicketTaskLinkDto(visible ? linked.Dto : null, HasTask: true, Projects: []);
        }

        var participants = TicketParticipants(ticketId);
        var eligible = await projects.QueryVisibleTo(userId)
            .AsNoTracking()
            .Where(p => participants.Contains(p.CustomerId))
            .OrderBy(p => p.Name)
            .Select(p => new TicketTaskProjectDto(p.Code, p.Name, p.Customer.Name))
            .ToListAsync(ct);
        return new TicketTaskLinkDto(null, HasTask: false, eligible);
    }

    /// <summary>
    /// Checks that a new task of the project's customer can be linked to the ticket and returns its
    /// id: the user sees the ticket (404), the customer takes part in it (403), no live task is
    /// linked yet (409).
    /// </summary>
    private async Task<long> EnsureTicketLinkableAsync(string ticketNumber, long customerId, CancellationToken ct)
    {
        var ticketId = await tickets.FindVisibleIdAsync(ticketNumber, ct);
        if (!await TicketParticipants(ticketId).AnyAsync(id => id == customerId, ct))
            throw new ForbiddenException("This project's customer does not take part in the ticket.");
        if (await _dbContext.ProjectTasks.AnyAsync(t => t.TicketId == ticketId && !t.IsDeleted, ct))
            throw new ConflictException($"A task already exists for ticket {ticketNumber}.");
        return ticketId;
    }

    /// <summary>The ticket of a task (its number in the tenant context), when the user sees it (null otherwise).</summary>
    private async Task<TaskTicketDto?> VisibleTicketAsync(long ticketId, CancellationToken ct)
    {
        if (tenant.TenantId is not { } tenantId)
            return null;
        return await tickets.QueryVisible()
            .Where(t => t.Id == ticketId)
            .Select(t => new TaskTicketDto(
                t.TenantTickets.Where(tt => tt.TenantId == tenantId).Select(tt => tt.Number).FirstOrDefault() ?? "",
                t.Title))
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>Live parties taking part in an exchange channel of the ticket.</summary>
    private IQueryable<long> TicketParticipants(long ticketId)
        => _dbContext.ChannelParticipants
            .Where(p => p.TicketChannel.TicketId == ticketId && !p.TicketChannel.IsDeleted
                        && !p.TicketChannel.IsInternal && !p.Party.IsDeleted)
            .Select(p => p.PartyId);
}
