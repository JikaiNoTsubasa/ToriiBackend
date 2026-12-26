using Torii.Api.Data;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Services.Auditing;

/// <summary>Actor of an event when it is not the scope's one (e.g. the user who just signed in).</summary>
public sealed record AuditActor(long? Id, string? Name, string? Email, bool IsSuperAdmin = false)
{
    public static AuditActor Of(User user) => new(user.Id, user.DisplayName, user.Email, user.IsSuperAdmin);
}

/// <summary>
/// Writes the audit entries that have no data trace (R43): security events, downloads, purges.
/// Each entry is saved in its own DbContext (never together with the request's pending changes),
/// and a failure is only logged: it never blocks the user (R48). Data changes are audited by
/// ToriiDbContext itself.
/// </summary>
public sealed class AuditWriter(
    IServiceScopeFactory scopes,
    IAuditContext audit,
    ITenantContext tenant,
    ILogger<AuditWriter> logger)
{
    public async Task WriteAsync(
        AuditAction action,
        string? entityType = null,
        string? entityId = null,
        string? entityLabel = null,
        object? details = null,
        AuditActor? actor = null,
        CancellationToken ct = default)
    {
        try
        {
            var entry = AuditChangeCollector.NewEntry(action, audit, tenant);
            entry.EntityType = entityType;
            entry.EntityId = entityId;
            entry.EntityLabel = entityLabel is { Length: > 256 } ? entityLabel[..256] : entityLabel;
            entry.Changes = AuditChangeCollector.Serialize(details);
            if (actor is not null)
            {
                entry.ActorId = actor.Id;
                entry.ActorName = actor.Name;
                entry.ActorEmail = actor.Email is { Length: > 256 } ? actor.Email[..256] : actor.Email;
                entry.IsSuperAdminActor = actor.IsSuperAdmin;
            }

            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ToriiDbContext>();
            db.AuditLogs.Add(entry);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Audit entry {Action} could not be written.", action);
        }
    }
}
