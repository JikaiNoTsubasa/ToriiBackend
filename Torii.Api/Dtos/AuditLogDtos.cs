using System.Text.Json;
using Torii.Api.Models;

namespace Torii.Api.Dtos;

/// <summary>Audit entry as listed (super admins only).</summary>
public record AuditLogListItemDto(
    long Id,
    DateTime OccurredAt,
    long? ActorId,
    string? ActorName,
    string? ActorEmail,
    bool IsSuperAdminActor,
    AuditSource Source,
    long? TenantId,
    string? TenantSlug,
    AuditAction Action,
    string? EntityType,
    string? EntityId,
    string? EntityLabel,
    string? HttpMethod,
    string? Path);

/// <summary>Audit entry with its changes (JSON) and the request details.</summary>
public record AuditLogDto(
    long Id,
    DateTime OccurredAt,
    long? ActorId,
    string? ActorName,
    string? ActorEmail,
    bool IsSuperAdminActor,
    AuditSource Source,
    long? TenantId,
    string? TenantSlug,
    AuditAction Action,
    string? EntityType,
    string? EntityId,
    string? EntityLabel,
    JsonElement? Changes,
    string? HttpMethod,
    string? Path,
    string? IpAddress,
    string? UserAgent,
    string? TraceId);

/// <summary>
/// Audit log filters (all optional): period (<see cref="From"/> / <see cref="To"/>, UTC, both
/// included), tenant, actor, action, source, entity (type and id); <see cref="Search"/> matches the
/// actor's name / email, the entity label and the path.
/// </summary>
public record AuditLogQuery(
    DateTime? From,
    DateTime? To,
    long? TenantId,
    long? ActorId,
    IReadOnlyCollection<AuditAction>? Actions,
    AuditSource? Source,
    string? EntityType,
    string? EntityId,
    string? Search,
    int Page,
    int PageSize);
