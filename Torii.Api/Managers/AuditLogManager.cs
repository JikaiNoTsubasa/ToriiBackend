using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;

namespace Torii.Api.Managers;

/// <summary>
/// Read side of the audit log (R49), for super admins only (platform controller): filtered pages,
/// details, CSV export. Entries are never changed here (append-only, R46).
/// </summary>
public class AuditLogManager(ToriiDbContext db) : ToriManager(db)
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;
    public const int MaxExportRows = 100_000;

    public async Task<PagedResult<AuditLogListItemDto>> ListAsync(AuditLogQuery query, CancellationToken ct = default)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var entries = Filter(query);

        var total = await entries.CountAsync(ct);
        var items = total == 0
            ? []
            : await entries
                .OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(ToListItem)
                .ToListAsync(ct);
        return new PagedResult<AuditLogListItemDto>(items, page, pageSize, total);
    }

    public async Task<AuditLogDto> GetAsync(long id, CancellationToken ct = default)
    {
        var entry = await _dbContext.AuditLogs.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct)
                    ?? throw NotFoundException.For("Audit entry", id);
        return new AuditLogDto(
            entry.Id, entry.OccurredAt, entry.ActorId, entry.ActorName, entry.ActorEmail, entry.IsSuperAdminActor,
            entry.Source, entry.TenantId, entry.TenantSlug, entry.Action, entry.EntityType, entry.EntityId,
            entry.EntityLabel, ParseChanges(entry.Changes), entry.HttpMethod, entry.Path, entry.IpAddress,
            entry.UserAgent, entry.TraceId);
    }

    /// <summary>The filtered entries as CSV (UTF-8 with BOM, newest first, <see cref="MaxExportRows"/> lines max).</summary>
    public async Task<byte[]> ExportCsvAsync(AuditLogQuery query, CancellationToken ct = default)
    {
        var rows = await Filter(query)
            .OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.Id)
            .Take(MaxExportRows)
            .ToListAsync(ct);

        var csv = new StringBuilder();
        csv.AppendLine("Id,OccurredAt,Source,Tenant,ActorId,Actor,ActorEmail,SuperAdmin,Action,EntityType,EntityId,EntityLabel,Changes,Method,Path,IpAddress,UserAgent,TraceId");
        foreach (var a in rows)
        {
            csv.AppendJoin(',',
                a.Id.ToString(CultureInfo.InvariantCulture),
                a.OccurredAt.ToString("O", CultureInfo.InvariantCulture),
                a.Source,
                Escape(a.TenantSlug ?? a.TenantId?.ToString(CultureInfo.InvariantCulture)),
                a.ActorId?.ToString(CultureInfo.InvariantCulture),
                Escape(a.ActorName),
                Escape(a.ActorEmail),
                a.IsSuperAdminActor ? "yes" : "no",
                a.Action,
                Escape(a.EntityType),
                Escape(a.EntityId),
                Escape(a.EntityLabel),
                Escape(a.Changes),
                a.HttpMethod,
                Escape(a.Path),
                a.IpAddress,
                Escape(a.UserAgent),
                Escape(a.TraceId));
            csv.AppendLine();
        }
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
    }

    private IQueryable<AuditLog> Filter(AuditLogQuery query)
    {
        var entries = _dbContext.AuditLogs.AsNoTracking();
        if (query.From is { } from)
        {
            var fromUtc = AsUtc(from);
            entries = entries.Where(a => a.OccurredAt >= fromUtc);
        }
        if (query.To is { } to)
        {
            var toUtc = AsUtc(to);
            entries = entries.Where(a => a.OccurredAt <= toUtc);
        }
        if (query.TenantId is { } tenantId)
            entries = entries.Where(a => a.TenantId == tenantId);
        if (query.ActorId is { } actorId)
            entries = entries.Where(a => a.ActorId == actorId);
        if (query.Actions is { Count: > 0 } actions)
        {
            var wanted = actions.Distinct().ToList();
            entries = entries.Where(a => wanted.Contains(a.Action));
        }
        if (query.Source is { } source)
            entries = entries.Where(a => a.Source == source);
        if (!string.IsNullOrWhiteSpace(query.EntityType))
            entries = entries.Where(a => a.EntityType == query.EntityType);
        if (!string.IsNullOrWhiteSpace(query.EntityId))
            entries = entries.Where(a => a.EntityId == query.EntityId);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = $"%{EscapeLike(query.Search.Trim())}%";
            entries = entries.Where(a => EF.Functions.ILike(a.ActorName ?? "", pattern, "\\")
                                      || EF.Functions.ILike(a.ActorEmail ?? "", pattern, "\\")
                                      || EF.Functions.ILike(a.EntityLabel ?? "", pattern, "\\")
                                      || EF.Functions.ILike(a.Path ?? "", pattern, "\\"));
        }
        return entries;
    }

    private static readonly Expression<Func<AuditLog, AuditLogListItemDto>> ToListItem = a => new AuditLogListItemDto(
        a.Id, a.OccurredAt, a.ActorId, a.ActorName, a.ActorEmail, a.IsSuperAdminActor, a.Source, a.TenantId,
        a.TenantSlug, a.Action, a.EntityType, a.EntityId, a.EntityLabel, a.HttpMethod, a.Path);

    private static JsonElement? ParseChanges(string? changes)
    {
        if (string.IsNullOrEmpty(changes))
            return null;
        using var document = JsonDocument.Parse(changes);
        return document.RootElement.Clone();
    }

    /// <summary>Query parameters come without kind: an unspecified time is read as UTC (timestamptz needs UTC).</summary>
    private static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    /// <summary>CSV field: quoted when it holds a separator, a quote or a line break.</summary>
    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "";
        return value.IndexOfAny([',', '"', '\n', '\r']) < 0 ? value : $"\"{value.Replace("\"", "\"\"")}\"";
    }

    /// <summary>Escapes LIKE wildcards typed by the user.</summary>
    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
