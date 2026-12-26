using System.ComponentModel.DataAnnotations;

namespace Torii.Api.Dtos;

/// <summary>
/// Ticket routing rule: the source party may send tickets to the target party.
/// <see cref="IsCrossTenant"/>: the parties belong to different tenants (managed by super admins).
/// </summary>
public record TicketEdgeDto(
    long Id,
    PartyRefDto Source,
    PartyRefDto Target,
    bool IsCrossTenant,
    bool IsActive,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

public record TicketEdgeCreateRequest(
    [Range(1, long.MaxValue)] long SourcePartyId,
    [Range(1, long.MaxValue)] long TargetPartyId);

public record TicketEdgeUpdateRequest(bool IsActive);
