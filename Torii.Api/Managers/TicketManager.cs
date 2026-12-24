using System.Linq.Expressions;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Microsoft.Extensions.Options;
using Torii.Api.Exceptions;
using Torii.Api.Models;
using Torii.Api.Services;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Managers;

/// <summary>
/// Tickets seen from the tenant context. Tickets are shared across tenants: a channel may link
/// parties of different tenants, and each tenant involved gives the ticket its own number
/// (<see cref="TenantTicket"/>, R27) next to the platform-wide reference (R28). Parties and
/// tenant numbers are not tenant-filtered by EF, so every query here names the tenant and the
/// user's parties explicitly (<see cref="ITenantContext.PartyIds"/>).
/// </summary>
public partial class TicketManager(
    ToriiDbContext db,
    ITenantContext tenant,
    TicketEdgeManager edges,
    IFileStorage storage,
    IOptions<FileStorageOptions> storageOptions,
    NotificationManager notifications) : ToriManager(db)
{
    /// <summary>Attempts at drawing a free random reference before giving up (R28).</summary>
    private const int ReferenceAttempts = 3;

    private long TenantId => tenant.TenantId ?? throw new InvalidOperationException("No tenant context.");
    private long UserId => tenant.UserId;

    /// <summary>The user's live parties of the tenant, as a list EF can translate.</summary>
    private List<long> PartyIds => tenant.PartyIds.ToList();

    /// <summary>
    /// Visibility rule (R25), to reuse for every ticket access (list, details, update…): a ticket
    /// is visible when one of the user's parties of the tenant takes part in one of its live
    /// exchange channels. Internal threads do not grant access. No exception for admins.
    /// </summary>
    public IQueryable<Ticket> QueryVisible()
    {
        var partyIds = PartyIds;
        return _dbContext.Tickets.Where(t => t.Channels!.Any(ch =>
            !ch.IsDeleted && !ch.IsInternal && ch.Participants.Any(p => partyIds.Contains(p.PartyId))));
    }

    /// <summary>Internal id of the ticket numbered <paramref name="number"/> in the tenant, when visible (404 otherwise).</summary>
    public async Task<long> FindVisibleIdAsync(string number, CancellationToken ct = default)
    {
        var tenantId = TenantId;
        return await QueryVisible()
                   .Where(t => t.TenantTickets.Any(tt => tt.TenantId == tenantId && tt.Number == number))
                   .Select(t => (long?)t.Id)
                   .FirstOrDefaultAsync(ct)
               ?? throw NotFoundException.For("Ticket", number);
    }

    /// <summary>Tenant number of a ticket found by its global reference (R28; 404 when not visible here).</summary>
    public async Task<TicketByReferenceDto> FindByReferenceAsync(string reference, CancellationToken ct = default)
    {
        if (!TicketReferences.TryNormalize(reference, out var normalized))
            throw new NotFoundException($"Ticket with reference '{reference}' was not found.");

        var tenantId = TenantId;
        var number = await QueryVisible()
            .Where(t => t.Reference == normalized)
            .Select(t => t.TenantTickets.Where(tt => tt.TenantId == tenantId).Select(tt => tt.Number).FirstOrDefault())
            .FirstOrDefaultAsync(ct);
        return number is null
            ? throw new NotFoundException($"Ticket with reference '{reference}' was not found.")
            : new TicketByReferenceDto(number);
    }

    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    /// <summary>
    /// One page of the tickets visible to the user, newest first, filtered by number / title /
    /// reference and by the status of the user's own channels (see <see cref="TicketListQuery"/>).
    /// </summary>
    public async Task<PagedResult<TicketListItemDto>> ListVisibleAsync(TicketListQuery query, CancellationToken ct = default)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var tenantId = TenantId;
        var partyIds = PartyIds;
        var tickets = QueryVisible().AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = $"%{EscapeLike(query.Search.Trim())}%";
            var reference = TicketReferences.TryNormalize(query.Search, out var normalized) ? normalized : null;
            tickets = tickets.Where(t =>
                t.TenantTickets.Any(tt => tt.TenantId == tenantId && EF.Functions.ILike(tt.Number, pattern, "\\"))
                || EF.Functions.ILike(t.Title, pattern, "\\")
                || EF.Functions.ILike(t.Reference, pattern, "\\")
                || t.Reference == reference);
        }

        if (query.Statuses is { } statuses)
        {
            // Only the channels the user takes part in count (the ones they see).
            var wanted = statuses.Distinct().ToList();
            tickets = tickets.Where(t => t.Channels!.Any(ch =>
                !ch.IsDeleted && !ch.IsInternal && wanted.Contains(ch.Status) &&
                ch.Participants.Any(p => partyIds.Contains(p.PartyId))));
        }

        if (query.Types is { } types)
        {
            var wantedTypes = types.Distinct().ToList();
            tickets = tickets.Where(t => wantedTypes.Contains(t.Type));
        }

        if (query.Priorities is { } priorities)
        {
            var wantedPriorities = priorities.Distinct().ToList();
            tickets = tickets.Where(t => wantedPriorities.Contains(t.Priority));
        }

        var total = await tickets.CountAsync(ct);
        var items = total == 0
            ? []
            : await Sort(tickets, query.Sort, query.Direction, tenantId)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(ToListItem(tenantId, partyIds))
                .AsSplitQuery()
                .ToListAsync(ct);

        return new PagedResult<TicketListItemDto>(items, page, pageSize, total);
    }

    /// <summary>
    /// Orders the list by <paramref name="field"/>, ties broken newest first (then by id) so that
    /// paging is stable. NUMBER sorts by the tenant's number.
    /// </summary>
    private static IOrderedQueryable<Ticket> Sort(
        IQueryable<Ticket> tickets, TicketSortField field, SortDirection direction, long tenantId)
    {
        var asc = direction == SortDirection.ASC;
        Expression<Func<Ticket, string?>> number =
            t => t.TenantTickets.Where(tt => tt.TenantId == tenantId).Select(tt => tt.Number).FirstOrDefault();
        IOrderedQueryable<Ticket> sorted = field switch
        {
            TicketSortField.NUMBER => asc ? tickets.OrderBy(number) : tickets.OrderByDescending(number),
            TicketSortField.TITLE => asc ? tickets.OrderBy(t => t.Title) : tickets.OrderByDescending(t => t.Title),
            // Stored as UPPERCASE names, whose alphabetical order matches the labels'.
            TicketSortField.TYPE => asc ? tickets.OrderBy(t => t.Type) : tickets.OrderByDescending(t => t.Type),
            // Stored as text: ranked by urgency (CASE) rather than alphabetically.
            TicketSortField.PRIORITY => asc ? tickets.OrderBy(PriorityRank) : tickets.OrderByDescending(PriorityRank),
            TicketSortField.CREATED_BY => asc
                ? tickets.OrderBy(t => t.CreatedBy == null ? null : t.CreatedBy.DisplayName)
                : tickets.OrderByDescending(t => t.CreatedBy == null ? null : t.CreatedBy.DisplayName),
            _ => asc ? tickets.OrderBy(t => t.CreatedAt) : tickets.OrderByDescending(t => t.CreatedAt),
        };
        return field == TicketSortField.CREATED_AT
            ? (asc ? sorted.ThenBy(t => t.Id) : sorted.ThenByDescending(t => t.Id))
            : sorted.ThenByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id);
    }

    /// <summary>Urgency rank of the priority: LOW = 0 … CRITICAL = 3.</summary>
    private static readonly Expression<Func<Ticket, int>> PriorityRank = t =>
        t.Priority == TicketPriority.CRITICAL ? 3
        : t.Priority == TicketPriority.HIGH ? 2
        : t.Priority == TicketPriority.MEDIUM ? 1
        : 0;

    /// <summary>Escapes LIKE wildcards typed by the user.</summary>
    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    /// <summary>
    /// The user's parties of the tenant that may send tickets, each with its allowed targets
    /// (active edges, possibly to parties of other tenants). Parties without any target are omitted.
    /// </summary>
    public async Task<IReadOnlyList<TicketSendOptionDto>> GetSendOptionsAsync(CancellationToken ct = default)
    {
        var partyIds = PartyIds;
        var rows = await edges.QuerySendable()
            .AsNoTracking()
            .Where(e => partyIds.Contains(e.SourcePartyId))
            .Select(e => new
            {
                Source = new PartyRefDto(e.SourceParty.Id, e.SourceParty.Name, e.SourceParty.Kind, e.SourceParty.TenantId, e.SourceParty.Tenant.Name),
                Target = new PartyRefDto(e.TargetParty.Id, e.TargetParty.Name, e.TargetParty.Kind, e.TargetParty.TenantId, e.TargetParty.Tenant.Name),
            })
            .ToListAsync(ct);

        return rows
            .GroupBy(r => r.Source)
            .OrderBy(g => g.Key.Name)
            .Select(g => new TicketSendOptionDto(
                g.Key,
                g.Select(r => r.Target).OrderBy(t => t.TenantId != g.Key.TenantId).ThenBy(t => t.Name).ToList()))
            .ToList();
    }

    /// <summary>
    /// Creates a ticket from <c>SourcePartyId</c> to <c>TargetPartyId</c>, with its channel (both
    /// parties as participants), a first message holding the content, its global reference and
    /// the number of every tenant involved. The user must be a member of the source party and an
    /// active edge must allow source → target. Everything is saved in a single transaction; then
    /// the target party's members are notified.
    /// </summary>
    public async Task<TicketListItemDto> CreateAsync(CreateTicketRequest request, CancellationToken ct = default)
    {
        var title = request.Title.Trim();
        var errors = new Dictionary<string, string[]>();
        if (title.Length == 0)
            errors["title"] = ["Title is required."];
        if (IsBlankHtml(request.Content))
            errors["content"] = ["Content is required."];
        if (errors.Count > 0)
            throw new ValidationException(errors);

        await EnsureCanSendAsync(request.SourcePartyId, request.TargetPartyId, ct);

        var now = DateTime.UtcNow;
        var channel = NewChannel(request.SourcePartyId, request.TargetPartyId, request.Content, UserId);
        var ticket = new Ticket
        {
            Reference = await NewReferenceAsync(now, ct),
            Title = title,
            Type = request.Type,
            Priority = request.Priority,
            CreatedById = UserId,
            CreatedAt = now,
            Channels = [channel],
        };
        foreach (var tenantId in await TenantsOfAsync([request.SourcePartyId, request.TargetPartyId], ct))
            ticket.TenantTickets.Add(new TenantTicket { TenantId = tenantId });

        _dbContext.Tickets.Add(ticket);
        // The tenant numbers are generated by PostgreSQL (trigger) and read back here.
        await _dbContext.SaveChangesAsync(ct);
        // The target party's members are told about the new ticket (its first message).
        await notifications.NotifyMessageAsync(ticket.Id, channel.Id, channel.Messages.Single().Id, UserId, ct);

        return await GetListItemAsync(ticket.Id, ct);
    }

    /// <summary>
    /// Changes the status of one channel of a ticket. Allowed to members of any of the user's
    /// parties taking part in that channel; otherwise the channel is reported as not found.
    /// </summary>
    public async Task<TicketListItemDto> UpdateChannelStatusAsync(
        string number, long channelId, TicketStatus status, CancellationToken ct = default)
    {
        var ticketId = await FindVisibleIdAsync(number, ct);
        var partyIds = PartyIds;
        // Internal threads have no status: reported as not found like any channel the user cannot change.
        var channel = await _dbContext.TicketChannels.FirstOrDefaultAsync(ch =>
                          ch.Id == channelId && ch.TicketId == ticketId && !ch.IsDeleted && !ch.IsInternal &&
                          ch.Participants.Any(p => partyIds.Contains(p.PartyId)), ct)
                      ?? throw NotFoundException.For("Ticket channel", $"{number}/{channelId}");

        if (channel.Status != status)
        {
            var now = DateTime.UtcNow;
            _dbContext.TicketActivities.Add(new TicketActivity
            {
                TicketChannelId = channel.Id,
                Type = TicketActivityType.STATUS_CHANGED,
                ActorId = UserId,
                CreatedAt = now,
                FromStatus = channel.Status,
                ToStatus = status,
            });
            channel.Status = status;
            channel.StatusChangedAt = now;
            channel.StatusChangedById = UserId;
            channel.UpdatedAt = now;
            channel.UpdatedById = UserId;
            await _dbContext.SaveChangesAsync(ct);
        }

        return await GetListItemAsync(ticketId, ct);
    }

    /// <summary>
    /// Changes the type and priority of a ticket the user sees (they are shared by all its
    /// channels and every tenant involved). 404 when the user takes part in no channel of it.
    /// </summary>
    public async Task<TicketListItemDto> UpdateClassificationAsync(
        string number, TicketType type, TicketPriority priority, CancellationToken ct = default)
    {
        var ticketId = await FindVisibleIdAsync(number, ct);
        var ticket = await _dbContext.Tickets.FirstAsync(t => t.Id == ticketId, ct);

        if (ticket.Type != type || ticket.Priority != priority)
        {
            // Type and priority belong to the ticket: the change is logged in the feed of every
            // channel (every side sees it), not only in the channels visible to the user.
            var channelIds = await _dbContext.TicketChannels
                .Where(ch => ch.TicketId == ticketId && !ch.IsDeleted)
                .Select(ch => ch.Id)
                .ToListAsync(ct);
            var now = DateTime.UtcNow;
            foreach (var channelId in channelIds)
            {
                if (ticket.Type != type)
                {
                    _dbContext.TicketActivities.Add(new TicketActivity
                    {
                        TicketChannelId = channelId,
                        Type = TicketActivityType.TYPE_CHANGED,
                        ActorId = UserId,
                        CreatedAt = now,
                        FromType = ticket.Type,
                        ToType = type,
                    });
                }
                if (ticket.Priority != priority)
                {
                    _dbContext.TicketActivities.Add(new TicketActivity
                    {
                        TicketChannelId = channelId,
                        Type = TicketActivityType.PRIORITY_CHANGED,
                        ActorId = UserId,
                        CreatedAt = now,
                        FromPriority = ticket.Priority,
                        ToPriority = priority,
                    });
                }
            }

            ticket.Type = type;
            ticket.Priority = priority;
            await _dbContext.SaveChangesAsync(ct);
        }

        return await GetListItemAsync(ticketId, ct);
    }

    private Task<TicketListItemDto> GetListItemAsync(long ticketId, CancellationToken ct)
        => _dbContext.Tickets
            .AsNoTracking()
            .Where(t => t.Id == ticketId)
            .Select(ToListItem(TenantId, PartyIds))
            .AsSplitQuery()
            .FirstAsync(ct);

    /// <summary>
    /// A random global reference not used yet (R28): drawn again when taken, up to
    /// <see cref="ReferenceAttempts"/> times (the unique index stays the authority).
    /// </summary>
    private async Task<string> NewReferenceAsync(DateTime createdAtUtc, CancellationToken ct)
    {
        for (var attempt = 0; attempt < ReferenceAttempts; attempt++)
        {
            var reference = TicketReferences.Generate(createdAtUtc);
            if (!await _dbContext.Tickets.AnyAsync(t => t.Reference == reference, ct))
                return reference;
        }
        throw new InvalidOperationException("Could not draw a free ticket reference.");
    }

    /// <summary>Distinct tenants of the parties.</summary>
    private async Task<List<long>> TenantsOfAsync(IEnumerable<long> partyIds, CancellationToken ct)
    {
        var ids = partyIds.Distinct().ToList();
        return await _dbContext.Parties
            .Where(p => ids.Contains(p.Id))
            .Select(p => p.TenantId)
            .Distinct()
            .ToListAsync(ct);
    }

    /// <summary>
    /// Gives the ticket a number in every tenant of <paramref name="partyIds"/> that has none yet
    /// (R27), to save with the change that brings those tenants in.
    /// </summary>
    private async Task InvolveTenantsAsync(long ticketId, IEnumerable<long> partyIds, CancellationToken ct)
    {
        var tenantIds = await TenantsOfAsync(partyIds, ct);
        var involved = await _dbContext.TenantTickets
            .Where(tt => tt.TicketId == ticketId && tenantIds.Contains(tt.TenantId))
            .Select(tt => tt.TenantId)
            .ToListAsync(ct);
        foreach (var tenantId in tenantIds.Except(involved))
            _dbContext.TenantTickets.Add(new TenantTicket { TenantId = tenantId, TicketId = ticketId });
    }

    /// <summary>
    /// List projection for the user in <paramref name="tenantId"/>: the tenant's number, only the
    /// channels the user takes part in (each with its own status; internal threads left out), and
    /// each participant tells whether it is one of the user's own parties (<c>IsOwn</c>).
    /// </summary>
    private static Expression<Func<Ticket, TicketListItemDto>> ToListItem(long tenantId, List<long> partyIds) => t => new TicketListItemDto(
        t.TenantTickets.Where(tt => tt.TenantId == tenantId).Select(tt => tt.Number).FirstOrDefault() ?? "",
        t.Reference,
        t.Title,
        t.Type,
        t.Priority,
        t.CreatedBy == null ? null : new UserRefDto(t.CreatedBy.Id, t.CreatedBy.DisplayName, t.CreatedBy.AvatarUrl),
        t.CreatedAt,
        t.Channels!
            .Where(ch => !ch.IsDeleted && !ch.IsInternal && ch.Participants.Any(p => partyIds.Contains(p.PartyId)))
            .OrderBy(ch => ch.Id)
            .Select(ch => new TicketChannelDto(
                ch.Id,
                ch.Status,
                ch.StatusChangedAt,
                ch.Participants
                    .OrderBy(p => p.Party.Name)
                    .Select(p => new ChannelParticipantDto(
                        p.PartyId,
                        p.Party.Name,
                        p.Party.Kind,
                        p.Party.TenantId,
                        p.Party.Tenant.Name,
                        partyIds.Contains(p.PartyId)))
                    .ToList()))
            .ToList());

    /// <summary>True when the HTML holds no visible text (e.g. "&lt;p&gt;&lt;/p&gt;").</summary>
    private static bool IsBlankHtml(string html)
        => string.IsNullOrWhiteSpace(WebUtility.HtmlDecode(HtmlTag().Replace(html, " ")));

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex HtmlTag();
}
