namespace Torii.Api.Models;

/// <summary>What an <see cref="AuditLog"/> entry records (R43).</summary>
public enum AuditAction
{
    // Data changes, collected from the EF change tracker (ToriiDbContext).
    CREATED,
    UPDATED,
    /// <summary>Hard delete, or soft delete (<c>IsDeleted</c> false → true).</summary>
    DELETED,
    /// <summary>Soft-deleted row brought back (<c>IsDeleted</c> true → false).</summary>
    RESTORED,
    /// <summary>Join row added (party member, role, feature, responsible, participant…).</summary>
    LINKED,
    /// <summary>Join row removed.</summary>
    UNLINKED,

    // Security events (no data trace).
    SIGNED_IN,
    SIGN_IN_FAILED,
    SIGNED_OUT,
    TOKEN_REFRESHED,
    SESSIONS_REVOKED,
    /// <summary>403 on a tenant role or feature check.</summary>
    ACCESS_DENIED,

    // Downloads of stored content.
    FILE_DOWNLOADED,
    EXPORTED,

    /// <summary>Retention purge of old entries (the only deletion of the audit log).</summary>
    AUDIT_PURGED,
}

/// <summary>Where an audited action comes from.</summary>
public enum AuditSource
{
    /// <summary>An HTTP request of a user.</summary>
    API,
    /// <summary>An email processed on behalf of its sender.</summary>
    INBOUND_EMAIL,
    /// <summary>A background job.</summary>
    WORKER,
    /// <summary>Startup seeding.</summary>
    SEED,
}

/// <summary>
/// Append-only audit entry (R43–R49), readable by super admins only. Platform data: neither an
/// <see cref="Entity"/> nor tenant-owned, and without foreign keys (ids are plain values, so the
/// history survives the deletion of what it describes). A PostgreSQL trigger rejects updates and
/// deletes, except for the retention purge.
/// </summary>
public class AuditLog
{
    public long Id { get; set; }

    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;

    /// <summary>Acting user (null = system, or anonymous for a failed sign-in).</summary>
    public long? ActorId { get; set; }

    /// <summary>Copied when the entry is written: stays readable after the account changes.</summary>
    public string? ActorName { get; set; }

    /// <summary>The actor's email, or the email typed for a failed sign-in.</summary>
    public string? ActorEmail { get; set; }

    public bool IsSuperAdminActor { get; set; }

    public AuditSource Source { get; set; } = AuditSource.API;

    /// <summary>Tenant of the action (null for platform actions).</summary>
    public long? TenantId { get; set; }
    public string? TenantSlug { get; set; }

    public AuditAction Action { get; set; }

    /// <summary>Entity (CLR or join table name) of a data change or download.</summary>
    public string? EntityType { get; set; }

    /// <summary>Key of the entity, as text (composite keys joined by "/").</summary>
    public string? EntityId { get; set; }

    /// <summary>Readable label (code, number, reference, email, name…) when available.</summary>
    public string? EntityLabel { get; set; }

    /// <summary>
    /// JSON details: <c>{ field: { from, to } }</c> for an update, the values for a creation /
    /// deletion, the keys of a join row, free details for the other actions. Sensitive values are
    /// replaced by "(changed)" and long texts are cut (R45).
    /// </summary>
    public string? Changes { get; set; }

    public string? HttpMethod { get; set; }
    public string? Path { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public string? TraceId { get; set; }
}
