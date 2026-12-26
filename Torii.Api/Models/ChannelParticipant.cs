namespace Torii.Api.Models;

/// <summary>
/// Party (team or customer, of any tenant) taking part in a <see cref="TicketChannel"/>. The
/// channel is bidirectional: all participants are equivalent. Composite key (channel, party):
/// a party appears only once per channel.
/// </summary>
public class ChannelParticipant
{
    public long TicketChannelId { get; set; }
    public TicketChannel TicketChannel { get; set; } = null!;

    public long PartyId { get; set; }
    public Party Party { get; set; } = null!;
}
