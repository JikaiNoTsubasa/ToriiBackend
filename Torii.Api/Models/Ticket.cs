namespace Torii.Api.Models;

/// <summary>
/// Ticket, shared by every tenant involved in it (a tenant is involved as soon as one of its
/// parties takes part in a channel). Identified by an internal <see cref="Id"/> (never exposed),
/// by each tenant's own number (<see cref="TenantTickets"/>) and by a platform-wide
/// <see cref="Reference"/> common to all of them.
/// </summary>
public class Ticket
{
    public long Id { get; set; }

    /// <summary>
    /// Platform-wide reference <c>TKYY-XXXX-XXXX</c> (UTC year of creation + 8 random Crockford
    /// base32 characters), the same for every tenant involved: see <c>TicketReferences</c>.
    /// </summary>
    public string Reference { get; set; } = null!;

    public string Title { get; set; } = null!;
    public ICollection<TicketChannel>? Channels { get; set; }

    /// <summary>Number of the ticket in each tenant involved.</summary>
    public ICollection<TenantTicket> TenantTickets { get; set; } = [];

    /// <summary>Kind of ticket (shared by all its channels).</summary>
    public TicketType Type { get; set; } = TicketType.REQUEST;

    /// <summary>Urgency (shared by all its channels).</summary>
    public TicketPriority Priority { get; set; } = TicketPriority.MEDIUM;

    /// <summary>User who created the ticket (null only for legacy rows without any message).</summary>
    public long? CreatedById { get; set; }
    public User? CreatedBy { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
