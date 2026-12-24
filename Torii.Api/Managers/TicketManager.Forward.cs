using Microsoft.EntityFrameworkCore;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Managers;

/// <summary>Forwarding a message of a ticket to another channel of the same ticket.</summary>
public partial class TicketManager
{
    /// <summary>
    /// Forwards message <paramref name="messageId"/> (in a channel the user sees) to another
    /// channel of the ticket: an existing channel of the user (<c>TargetChannelId</c>), or the
    /// channel between <c>SourcePartyId</c> (a party of the user) and <c>TargetPartyId</c>, reused
    /// if it exists and created otherwise (an active edge is then required, and a target of
    /// another tenant gets its number for the ticket). The forward is a new message authored by the
    /// user, holding the optional comment and a link to the root original (a forward without
    /// comment is never chained).
    /// </summary>
    public async Task<ForwardResultDto> ForwardMessageAsync(
        string number, long channelId, long messageId, ForwardMessageRequest request, CancellationToken ct = default)
    {
        var hasChannel = request.TargetChannelId is not null;
        var hasPair = request.SourcePartyId is not null && request.TargetPartyId is not null;
        if (hasChannel == hasPair)
            throw new ValidationException("Choose either an existing channel or a source and a target party.");

        var ticketId = await FindVisibleIdAsync(number, ct);
        await FindVisibleChannelAsync(ticketId, number, channelId, ct);

        var original = await _dbContext.TicketMessages
                           .AsNoTracking()
                           .Where(m => m.Id == messageId && m.TicketChannelId == channelId && !m.IsDeleted)
                           .Select(m => new { m.Id, m.ForwardedFromId, m.Content })
                           .FirstOrDefaultAsync(ct)
                       ?? throw NotFoundException.For("Message", messageId);
        var rootId = original.ForwardedFromId is { } forwardedFrom && IsBlankHtml(original.Content)
            ? forwardedFrom
            : original.Id;

        var (target, created) = hasChannel
            ? (await FindVisibleChannelAsync(ticketId, number, request.TargetChannelId!.Value, ct), false)
            : await FindOrCreateChannelAsync(ticketId, request.SourcePartyId!.Value, request.TargetPartyId!.Value, ct);

        if (!created && target.Id == channelId)
            throw new ValidationException("The message is already in this channel: pick another one.");

        var now = DateTime.UtcNow;
        var forward = new TicketMessage
        {
            TicketChannel = target,
            AuthorId = UserId,
            Content = request.Comment is { } comment && !IsBlankHtml(comment) ? comment : "",
            ForwardedFromId = rootId,
            CreatedAt = now,
            CreatedById = UserId,
            UpdatedAt = null,
        };
        _dbContext.TicketMessages.Add(forward);
        if (!created)
        {
            target.UpdatedAt = now;
            target.UpdatedById = UserId;
        }
        await _dbContext.SaveChangesAsync(ct);
        await notifications.NotifyMessageAsync(ticketId, target.Id, forward.Id, UserId, ct);

        return new ForwardResultDto(target.Id, created, await GetMessageAsync(forward.Id, ct));
    }

    /// <summary>
    /// Live channel of the ticket between the two parties, or a new one. Reusing an existing
    /// channel needs no edge (like replying); creating one does, and brings the target's tenant in.
    /// </summary>
    private async Task<(TicketChannel Channel, bool Created)> FindOrCreateChannelAsync(
        long ticketId, long sourcePartyId, long targetPartyId, CancellationToken ct)
    {
        EnsureOwnParty(sourcePartyId);

        var existing = await _dbContext.TicketChannels.FirstOrDefaultAsync(ch =>
            ch.TicketId == ticketId && !ch.IsDeleted && !ch.IsInternal &&
            ch.Participants.Any(p => p.PartyId == sourcePartyId) &&
            ch.Participants.Any(p => p.PartyId == targetPartyId), ct);
        if (existing is not null)
            return (existing, false);

        await EnsureCanSendAsync(sourcePartyId, targetPartyId, ct);
        var channel = NewEmptyChannel(sourcePartyId, targetPartyId, UserId);
        channel.TicketId = ticketId;
        _dbContext.TicketChannels.Add(channel);
        await InvolveTenantsAsync(ticketId, [targetPartyId], ct);
        return (channel, true);
    }
}
