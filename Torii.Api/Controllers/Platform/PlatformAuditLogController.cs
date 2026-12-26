using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Dtos;
using Torii.Api.Managers;
using Torii.Api.Models;

namespace Torii.Api.Controllers.Platform;

/// <summary>Audit log of every action (R43–R49), readable by super admins only.</summary>
[Authorize(Roles = PlatformRoles.SuperAdmin)]
[Route("api/platform/audit-logs")]
public class PlatformAuditLogController(AuditLogManager auditLogs) : ToriController
{
    /// <summary>
    /// Entries newest first. Filters (optional): <c>from</c> / <c>to</c> (UTC, included),
    /// <c>tenantId</c>, <c>actorId</c>, <c>action</c> (repeatable), <c>source</c>, <c>entityType</c>,
    /// <c>entityId</c>, <c>search</c> (actor, label, path). <c>pageSize</c> is capped at 200.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<PagedResult<AuditLogListItemDto>>> List(
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] long? tenantId,
        [FromQuery] long? actorId,
        [FromQuery(Name = "action")] AuditAction[]? actions,
        [FromQuery] AuditSource? source,
        [FromQuery] string? entityType,
        [FromQuery] string? entityId,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = AuditLogManager.DefaultPageSize,
        CancellationToken ct = default)
        => Ok(await auditLogs.ListAsync(
            new AuditLogQuery(from, to, tenantId, actorId, actions, source, entityType, entityId, search, page, pageSize), ct));

    [HttpGet("{id:long}")]
    public async Task<ActionResult<AuditLogDto>> Get(long id, CancellationToken ct)
        => Ok(await auditLogs.GetAsync(id, ct));

    /// <summary>The filtered entries as a CSV file (100 000 lines max).</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export(
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] long? tenantId,
        [FromQuery] long? actorId,
        [FromQuery(Name = "action")] AuditAction[]? actions,
        [FromQuery] AuditSource? source,
        [FromQuery] string? entityType,
        [FromQuery] string? entityId,
        [FromQuery] string? search,
        CancellationToken ct = default)
    {
        var csv = await auditLogs.ExportCsvAsync(
            new AuditLogQuery(from, to, tenantId, actorId, actions, source, entityType, entityId, search, 1, AuditLogManager.MaxExportRows), ct);
        return File(csv, "text/csv", $"torii-audit-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv");
    }
}
