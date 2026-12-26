using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Managers;

/// <summary>
/// Ticket details and conversations: what a user sees of a ticket depends on their parties of
/// the tenant — only the channels one of them takes part in, with their messages, and the
/// internal threads of their parties (seen by that party's members only).
/// </summary>
public partial class TicketManager
{
    /// <summary>A channel is visible when one of the user's parties (<paramref name="partyIds"/>) takes part in it.</summary>
    private static Expression<Func<TicketChannel, bool>> VisibleChannel(List<long> partyIds) => ch =>
        !ch.IsDeleted && ch.Participants.Any(p => partyIds.Contains(p.PartyId));

    /// <summary>
    /// Ticket details for the user: header + the user's channels, each with its participants and
    /// messages (oldest first). 404 when the user sees no channel.
    /// </summary>
    public async Task<TicketDetailDto> GetDetailAsync(string number, CancellationToken ct = default)
    {
        var ticketId = await FindVisibleIdAsync(number, ct);
        var partyIds = PartyIds;
        var userId = UserId;

        var header = await _dbContext.Tickets
            .AsNoTracking()
            .Where(t => t.Id == ticketId)
            .Select(t => new
            {
                t.Reference,
                t.Title,
                t.Type,
                t.Priority,
                CreatedBy = t.CreatedBy == null
                    ? null
                    : new UserRefDto(t.CreatedBy.Id, t.CreatedBy.DisplayName, t.CreatedBy.AvatarUrl),
                t.CreatedAt,
            })
            .FirstAsync(ct);

        var channels = await _dbContext.TicketChannels
            .AsNoTracking()
            .Where(ch => ch.TicketId == ticketId)
            .Where(VisibleChannel(partyIds))
            .OrderByDescending(ch => ch.IsInternal).ThenBy(ch => ch.Id)
            .Select(ch => new
            {
                ch.Id,
                ch.IsInternal,
                ch.Status,
                ch.StatusChangedAt,
                Participants = ch.Participants
                    .OrderBy(p => p.Party.Name)
                    .Select(p => new ChannelParticipantDto(
                        p.PartyId, p.Party.Name, p.Party.Kind, p.Party.TenantId, p.Party.Tenant.Name,
                        partyIds.Contains(p.PartyId)))
                    .ToList(),
            })
            .ToListAsync(ct);

        var channelIds = channels.Select(ch => ch.Id).ToList();
        var messages = await _dbContext.TicketMessages
            .AsNoTracking()
            .Where(m => channelIds.Contains(m.TicketChannelId) && !m.IsDeleted)
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id)
            .Select(ToMessage(userId, partyIds))
            .ToListAsync(ct);
        var messagesByChannel = messages.ToLookup(m => m.ChannelId);

        var activities = await _dbContext.TicketActivities
            .AsNoTracking()
            .Where(a => channelIds.Contains(a.TicketChannelId))
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
            .Select(a => new
            {
                a.TicketChannelId,
                Dto = new TicketActivityDto(
                    a.Id,
                    a.Type,
                    new UserRefDto(a.Actor.Id, a.Actor.DisplayName, a.Actor.AvatarUrl),
                    a.CreatedAt,
                    a.FromStatus,
                    a.ToStatus,
                    a.FromType,
                    a.ToType,
                    a.FromPriority,
                    a.ToPriority,
                    a.ChannelFile == null
                        ? null
                        : new FileRefDto(
                            a.ChannelFile.StoredFileId,
                            a.ChannelFile.StoredFile.FileName,
                            a.ChannelFile.StoredFile.ContentType,
                            a.ChannelFile.StoredFile.Size)),
            })
            .ToListAsync(ct);
        var activitiesByChannel = activities.ToLookup(a => a.TicketChannelId, a => a.Dto);

        var files = await _dbContext.ChannelFiles
            .AsNoTracking()
            .Where(cf => channelIds.Contains(cf.TicketChannelId) && !cf.IsDeleted)
            .OrderBy(cf => cf.CreatedAt).ThenBy(cf => cf.Id)
            .Select(cf => new
            {
                cf.TicketChannelId,
                cf.StoredFileId,
                cf.StoredFile.FileName,
                cf.StoredFile.ContentType,
                cf.StoredFile.Size,
                cf.CreatedById,
                cf.CreatedAt,
                IsForwarded = cf.ForwardedFromChannelId != null,
            })
            .ToListAsync(ct);
        // CreatedById has no navigation: resolve who added each file in one query.
        var adderIds = files.Select(f => f.CreatedById).Distinct().ToList();
        var adders = await _dbContext.Users
            .AsNoTracking()
            .Where(u => adderIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new UserRefDto(u.Id, u.DisplayName, u.AvatarUrl), ct);
        var filesByChannel = files.ToLookup(
            f => f.TicketChannelId,
            f => new ChannelFileDto(
                f.StoredFileId, f.FileName, f.ContentType, f.Size,
                adders.GetValueOrDefault(f.CreatedById) ?? new UserRefDto(f.CreatedById, "Unknown user", ""),
                f.CreatedAt, f.IsForwarded));

        var ownParties = await OwnPartiesOfTicket(ticketId)
            .AsNoTracking()
            .OrderBy(p => p.Name)
            .Select(TicketEdgeManager.ToPartyRef)
            .ToListAsync(ct);

        return new TicketDetailDto(
            number,
            header.Reference,
            header.Title,
            header.Type,
            header.Priority,
            header.CreatedBy,
            header.CreatedAt,
            channels
                .Select(ch => new TicketChannelDetailDto(
                    ch.Id,
                    ch.IsInternal,
                    ch.Status,
                    ch.StatusChangedAt,
                    ch.Participants,
                    messagesByChannel[ch.Id].ToList(),
                    activitiesByChannel[ch.Id].ToList(),
                    filesByChannel[ch.Id].ToList()))
                .ToList(),
            ownParties);
    }

    /// <summary>
    /// The user's parties of the tenant taking part in a live exchange channel of the ticket: the
    /// parties that may have an internal thread on it.
    /// </summary>
    private IQueryable<Party> OwnPartiesOfTicket(long ticketId)
    {
        var partyIds = PartyIds;
        return _dbContext.Parties.Where(p =>
            partyIds.Contains(p.Id) &&
            _dbContext.ChannelParticipants.Any(cp =>
                cp.PartyId == p.Id &&
                cp.TicketChannel.TicketId == ticketId &&
                !cp.TicketChannel.IsDeleted &&
                !cp.TicketChannel.IsInternal));
    }

    /// <summary>
    /// Posts in the internal thread of <paramref name="partyId"/> on the ticket, creating the
    /// thread with this first message when it does not exist yet. Only members of that party see
    /// it (and are notified). 404 when the party takes no part in the ticket or is not one of the
    /// user's parties.
    /// </summary>
    public async Task<TicketMessageDto> PostInternalMessageAsync(
        string number, long partyId, PostMessageRequest request, CancellationToken ct = default)
    {
        if (IsBlankHtml(request.Content))
            throw new ValidationException(new Dictionary<string, string[]> { ["content"] = ["Content is required."] });

        var ticketId = await FindVisibleIdAsync(number, ct);
        if (!await OwnPartiesOfTicket(ticketId).AnyAsync(p => p.Id == partyId, ct))
            throw NotFoundException.For("Internal thread", $"{number}/{partyId}");

        var now = DateTime.UtcNow;
        var channel = await _dbContext.TicketChannels.FirstOrDefaultAsync(ch =>
            ch.TicketId == ticketId && ch.IsInternal && !ch.IsDeleted &&
            ch.Participants.Any(p => p.PartyId == partyId), ct);
        if (channel is null)
        {
            channel = new TicketChannel
            {
                TicketId = ticketId,
                IsInternal = true,
                CreatedAt = now,
                CreatedById = UserId,
                UpdatedAt = null,
                Participants = [new ChannelParticipant { PartyId = partyId }],
            };
            _dbContext.TicketChannels.Add(channel);
        }

        var message = new TicketMessage
        {
            TicketChannel = channel,
            AuthorId = UserId,
            Content = request.Content,
            CreatedAt = now,
            CreatedById = UserId,
            UpdatedAt = null,
        };
        _dbContext.TicketMessages.Add(message);
        channel.UpdatedAt = now;
        channel.UpdatedById = UserId;
        await _dbContext.SaveChangesAsync(ct);
        // Recipients = members of the channel's party: the colleagues only.
        await notifications.NotifyMessageAsync(ticketId, channel.Id, message.Id, UserId, ct);

        return await GetMessageAsync(message.Id, ct);
    }

    /// <summary>
    /// Posts a reply in one channel of the ticket. Only members of a party of that channel can
    /// post; otherwise the channel is reported as not found (no leak).
    /// </summary>
    public async Task<TicketMessageDto> PostMessageAsync(
        string number, long channelId, PostMessageRequest request, CancellationToken ct = default)
    {
        if (IsBlankHtml(request.Content))
            throw new ValidationException(new Dictionary<string, string[]> { ["content"] = ["Content is required."] });

        var ticketId = await FindVisibleIdAsync(number, ct);
        var channel = await FindVisibleChannelAsync(ticketId, number, channelId, ct);

        var now = DateTime.UtcNow;
        var message = new TicketMessage
        {
            TicketChannelId = channel.Id,
            AuthorId = UserId,
            Content = request.Content,
            CreatedAt = now,
            CreatedById = UserId,
            UpdatedAt = null,
        };
        _dbContext.TicketMessages.Add(message);
        channel.UpdatedAt = now;
        channel.UpdatedById = UserId;
        await _dbContext.SaveChangesAsync(ct);
        await notifications.NotifyMessageAsync(ticketId, channel.Id, message.Id, UserId, ct);

        return await GetMessageAsync(message.Id, ct);
    }

    /// <summary>
    /// Opens a new channel on an existing ticket, from one of the user's parties (who must already
    /// see the ticket) to a party allowed by an active ticket edge, possibly of another tenant
    /// (which then gets its number for the ticket), with a first message. 409 if a live channel
    /// already links these two parties on this ticket.
    /// </summary>
    public async Task<TicketDetailDto> OpenChannelAsync(string number, OpenChannelRequest request, CancellationToken ct = default)
    {
        if (IsBlankHtml(request.Content))
            throw new ValidationException(new Dictionary<string, string[]> { ["content"] = ["Content is required."] });

        var ticketId = await FindVisibleIdAsync(number, ct);
        await EnsureCanSendAsync(request.SourcePartyId, request.TargetPartyId, ct);

        var alreadyLinked = await _dbContext.TicketChannels.AnyAsync(ch =>
            ch.TicketId == ticketId && !ch.IsDeleted &&
            ch.Participants.Any(p => p.PartyId == request.SourcePartyId) &&
            ch.Participants.Any(p => p.PartyId == request.TargetPartyId), ct);
        if (alreadyLinked)
            throw new ConflictException("A channel already links these two parties on this ticket.");

        var channel = NewChannel(request.SourcePartyId, request.TargetPartyId, request.Content, UserId);
        channel.TicketId = ticketId;
        _dbContext.TicketChannels.Add(channel);
        await InvolveTenantsAsync(ticketId, [request.TargetPartyId], ct);
        await _dbContext.SaveChangesAsync(ct);
        await notifications.NotifyMessageAsync(ticketId, channel.Id, channel.Messages.Single().Id, UserId, ct);

        return await GetDetailAsync(number, ct);
    }

    /// <summary>The user is a member of the source party (of the tenant) and an active edge allows source → target.</summary>
    private async Task EnsureCanSendAsync(long sourcePartyId, long targetPartyId, CancellationToken ct)
    {
        EnsureOwnParty(sourcePartyId);
        if (!await edges.CanSendAsync(sourcePartyId, targetPartyId, ct))
            throw new ForbiddenException("The source party is not allowed to send tickets to this party.");
    }

    /// <summary>The party is one of the user's live parties of the tenant.</summary>
    private void EnsureOwnParty(long partyId)
    {
        if (!tenant.PartyIds.Contains(partyId))
            throw new ForbiddenException("You are not a member of the source party in this organization.");
    }

    /// <summary>A live channel of the ticket where one of the user's parties takes part (404 otherwise).</summary>
    private async Task<TicketChannel> FindVisibleChannelAsync(long ticketId, string number, long channelId, CancellationToken ct)
        => await _dbContext.TicketChannels
               .Where(ch => ch.Id == channelId && ch.TicketId == ticketId)
               .Where(VisibleChannel(PartyIds))
               .FirstOrDefaultAsync(ct)
           ?? throw NotFoundException.For("Ticket channel", $"{number}/{channelId}");

    private Task<TicketMessageDto> GetMessageAsync(long messageId, CancellationToken ct)
        => _dbContext.TicketMessages
            .AsNoTracking()
            .Where(m => m.Id == messageId)
            .Select(ToMessage(UserId, PartyIds))
            .FirstAsync(ct);

    /// <summary>New channel between two parties, with the first message authored by the user.</summary>
    private static TicketChannel NewChannel(long sourcePartyId, long targetPartyId, string content, long userId)
    {
        var channel = NewEmptyChannel(sourcePartyId, targetPartyId, userId);
        channel.Messages.Add(new TicketMessage
        {
            AuthorId = userId,
            Content = content,
            CreatedById = userId,
            UpdatedAt = null,
        });
        return channel;
    }

    /// <summary>New channel between two parties, with its CHANNEL_OPENED activity (no message).</summary>
    private static TicketChannel NewEmptyChannel(long sourcePartyId, long targetPartyId, long userId)
    {
        var now = DateTime.UtcNow;
        return new TicketChannel
        {
            CreatedAt = now,
            CreatedById = userId,
            UpdatedAt = null,
            Participants =
            [
                new ChannelParticipant { PartyId = sourcePartyId },
                new ChannelParticipant { PartyId = targetPartyId },
            ],
            Activities =
            [
                new TicketActivity { Type = TicketActivityType.CHANNEL_OPENED, ActorId = userId, CreatedAt = now },
            ],
        };
    }

    /// <summary>
    /// Message projection for the user: the author's party in the channel, and whether the author
    /// is on the user's side (a member of one of the user's own parties in that channel).
    /// </summary>
    private static Expression<Func<TicketMessage, TicketMessageDto>> ToMessage(long userId, List<long> partyIds) => m => new TicketMessageDto(
        m.Id,
        m.TicketChannelId,
        new UserRefDto(m.Author.Id, m.Author.DisplayName, m.Author.AvatarUrl),
        m.TicketChannel.Participants
            .Where(p => p.Party.Members.Any(u => u.Id == m.AuthorId))
            .Select(p => p.Party.Name)
            .FirstOrDefault(),
        m.AuthorId == userId,
        m.TicketChannel.Participants.Any(p =>
            partyIds.Contains(p.PartyId) && p.Party.Members.Any(u => u.Id == m.AuthorId)),
        m.Content,
        m.CreatedAt,
        m.ForwardedFrom == null
            ? null
            : new ForwardedMessageDto(
                m.ForwardedFrom.Id,
                new UserRefDto(m.ForwardedFrom.Author.Id, m.ForwardedFrom.Author.DisplayName, m.ForwardedFrom.Author.AvatarUrl),
                m.ForwardedFrom.TicketChannel.Participants
                    .Where(p => p.Party.Members.Any(u => u.Id == m.ForwardedFrom.AuthorId))
                    .Select(p => p.Party.Name)
                    .FirstOrDefault(),
                m.ForwardedFrom.Content,
                m.ForwardedFrom.CreatedAt));
}
