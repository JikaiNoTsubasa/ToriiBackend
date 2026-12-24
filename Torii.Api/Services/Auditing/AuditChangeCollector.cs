using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Torii.Api.Models;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Services.Auditing;

/// <summary>
/// Turns the pending changes of the EF change tracker into <see cref="AuditLog"/> entries (R43–R45).
/// Collected <b>before</b> the save (states and original values are lost after it), completed
/// <b>after</b> it (database-generated keys and codes are known then). Used by ToriiDbContext.
/// </summary>
public static class AuditChangeCollector
{
    /// <summary>A change seen before the save, completed into an entry after it.</summary>
    /// <remarks><see cref="Changes"/> is null for a creation: computed after the save, with the generated values.</remarks>
    public sealed record PendingChange(EntityEntry Entry, AuditAction Action, Dictionary<string, object?>? Changes);

    /// <summary>Technical or derived data, never audited (R43).</summary>
    private static readonly HashSet<Type> IgnoredTypes =
    [
        typeof(AuditLog), typeof(Notification), typeof(RefreshToken), typeof(TenantCounter),
    ];

    /// <summary>Bookkeeping columns: a change of these alone is not an action.</summary>
    private static readonly HashSet<string> BookkeepingProperties =
    [
        nameof(Entity.UpdatedAt), nameof(Entity.UpdatedById),
        nameof(InboundMailbox.LastPolledAt), nameof(InboundMailbox.LastSuccessAt), nameof(InboundMailbox.LastError),
    ];

    /// <summary>Values never written to the audit log (R45).</summary>
    private static readonly HashSet<string> SensitiveProperties =
    [
        nameof(User.PasswordHash), nameof(InboundMailbox.ProtectedSecret), nameof(RefreshToken.Token),
    ];

    /// <summary>Properties tried, in order, for a readable label.</summary>
    private static readonly string[] LabelProperties =
        ["Reference", "Code", "Number", "Email", "Slug", "Name", "Title", "FileName", "DisplayName"];

    private const string Masked = "(changed)";
    private const int MaxTextLength = 2000;
    private const int MaxLabelLength = 256;

    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static List<PendingChange> Collect(ChangeTracker tracker)
    {
        var pending = new List<PendingChange>();
        foreach (var entry in tracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)
                || IgnoredTypes.Contains(entry.Metadata.ClrType))
                continue;

            var isLink = IsLink(entry);
            switch (entry.State)
            {
                case EntityState.Added:
                    pending.Add(new PendingChange(entry, isLink ? AuditAction.LINKED : AuditAction.CREATED, null));
                    break;
                case EntityState.Deleted:
                    pending.Add(new PendingChange(entry, isLink ? AuditAction.UNLINKED : AuditAction.DELETED, Values(entry, current: false)));
                    break;
                case EntityState.Modified:
                    var changes = Modified(entry);
                    if (changes.Count == 0)
                        break;
                    pending.Add(new PendingChange(entry, SoftDeleteAction(entry) ?? AuditAction.UPDATED, changes));
                    break;
            }
        }
        return pending;
    }

    /// <summary>Builds the entry of a change, once the save produced its keys.</summary>
    public static AuditLog ToEntry(PendingChange change, IAuditContext audit, ITenantContext tenant)
    {
        var entry = change.Entry;
        var key = entry.Metadata.FindPrimaryKey();
        var entityId = key is null
            ? null
            : string.Join("/", key.Properties.Select(p => entry.Property(p.Name).CurrentValue));

        var tenantId = entry.Metadata.FindProperty(nameof(ITenantOwned.TenantId)) is { } tenantProperty
            ? entry.Property(tenantProperty.Name).CurrentValue as long?
            : null;
        tenantId ??= tenant.TenantId;

        var log = NewEntry(change.Action, audit, tenant, tenantId);
        log.EntityType = entry.Metadata.ShortName();
        log.EntityId = Truncate(entityId, 64);
        log.EntityLabel = Label(entry);
        log.Changes = Serialize(change.Changes ?? Values(entry, current: true));
        return log;
    }

    /// <summary>An entry with the actor, source, tenant and request of the scope.</summary>
    public static AuditLog NewEntry(AuditAction action, IAuditContext audit, ITenantContext tenant, long? tenantId = null)
    {
        tenantId ??= tenant.TenantId;
        return new AuditLog
        {
            OccurredAt = DateTime.UtcNow,
            ActorId = audit.ActorId,
            ActorName = Truncate(audit.ActorName, 128),
            ActorEmail = Truncate(audit.ActorEmail, 256),
            IsSuperAdminActor = audit.IsSuperAdminActor,
            Source = audit.Source,
            TenantId = tenantId,
            TenantSlug = tenantId is not null && tenantId == tenant.TenantId ? tenant.Slug : null,
            Action = action,
            HttpMethod = audit.HttpMethod,
            Path = audit.Path,
            IpAddress = audit.IpAddress,
            UserAgent = audit.UserAgent,
            TraceId = Truncate(audit.TraceId, 128),
        };
    }

    public static string? Serialize(object? details)
        => details is null ? null : JsonSerializer.Serialize(details, Json);

    /// <summary>A join row: a property bag (many-to-many table) or a composite key without an Id.</summary>
    private static bool IsLink(EntityEntry entry)
        => entry.Metadata.IsPropertyBag
           || entry.Metadata.FindPrimaryKey() is { Properties.Count: > 1 };

    /// <summary>DELETED / RESTORED when the change flips <c>IsDeleted</c>.</summary>
    private static AuditAction? SoftDeleteAction(EntityEntry entry)
    {
        if (entry.Metadata.FindProperty(nameof(Entity.IsDeleted)) is null)
            return null;
        var property = entry.Property(nameof(Entity.IsDeleted));
        if (!property.IsModified || Equals(property.OriginalValue, property.CurrentValue))
            return null;
        return property.CurrentValue is true ? AuditAction.DELETED : AuditAction.RESTORED;
    }

    /// <summary>Non-null values of a created / deleted row.</summary>
    private static Dictionary<string, object?> Values(EntityEntry entry, bool current)
    {
        var values = new Dictionary<string, object?>();
        foreach (var property in entry.Properties)
        {
            var value = current ? property.CurrentValue : property.OriginalValue;
            if (value is null || BookkeepingProperties.Contains(property.Metadata.Name))
                continue;
            values[property.Metadata.Name] = Clean(property.Metadata.Name, value);
        }
        return values;
    }

    /// <summary><c>{ field: { from, to } }</c> of the really changed columns (bookkeeping ones left out).</summary>
    private static Dictionary<string, object?> Modified(EntityEntry entry)
    {
        var changes = new Dictionary<string, object?>();
        foreach (var property in entry.Properties)
        {
            if (!property.IsModified || BookkeepingProperties.Contains(property.Metadata.Name)
                || Equals(property.OriginalValue, property.CurrentValue))
                continue;
            var name = property.Metadata.Name;
            changes[name] = SensitiveProperties.Contains(name)
                ? Masked
                : new { from = Clean(name, property.OriginalValue), to = Clean(name, property.CurrentValue) };
        }
        return changes;
    }

    private static object? Clean(string name, object? value) => value switch
    {
        null => null,
        _ when SensitiveProperties.Contains(name) => Masked,
        string text => Truncate(text, MaxTextLength),
        _ => value,
    };

    private static string? Label(EntityEntry entry)
    {
        foreach (var name in LabelProperties)
            if (entry.Metadata.FindProperty(name) is not null && entry.Property(name).CurrentValue is string { Length: > 0 } label)
                return Truncate(label, MaxLabelLength);
        return null;
    }

    private static string? Truncate(string? value, int max)
        => value is null || value.Length <= max ? value : value[..max];
}
