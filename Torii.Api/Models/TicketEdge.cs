namespace Torii.Api.Models;

/// <summary>
/// Ticket routing rule: <see cref="SourceParty"/> may send tickets to <see cref="TargetParty"/>.
/// Directed: A → B does not allow B → A (add the reverse edge for that). Only one live edge per
/// (source, target) pair, and a party cannot target itself (see ToriiDbContext). An edge whose
/// parties belong to different tenants is a cross-tenant edge, managed by super admins only;
/// otherwise it is managed by the tenant admins of the parties' tenant. Not tenant-owned: a
/// cross-tenant edge belongs to both tenants.
/// </summary>
public class TicketEdge : Entity
{
    public long SourcePartyId { get; set; }
    public Party SourceParty { get; set; } = null!;

    public long TargetPartyId { get; set; }
    public Party TargetParty { get; set; } = null!;
}
