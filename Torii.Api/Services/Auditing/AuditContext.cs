using Torii.Api.Models;

namespace Torii.Api.Services.Auditing;

/// <summary>
/// Who is acting in the current scope, and from where (R44): filled for each HTTP request by
/// <see cref="AuditContextMiddleware"/>, and explicitly by background work through
/// <see cref="Use"/> (the inbound email worker acting as a sender, the seeder…). Scoped.
/// </summary>
public interface IAuditContext
{
    long? ActorId { get; }
    string? ActorName { get; }
    string? ActorEmail { get; }
    bool IsSuperAdminActor { get; }
    AuditSource Source { get; }
    string? HttpMethod { get; }
    string? Path { get; }
    string? IpAddress { get; }
    string? UserAgent { get; }
    string? TraceId { get; }

    /// <summary>Acts as another source / actor until disposed (then the previous values come back).</summary>
    IDisposable Use(AuditSource source, long? actorId = null, string? actorName = null, string? actorEmail = null,
        bool isSuperAdmin = false);
}

/// <inheritdoc />
public sealed class AuditContext : IAuditContext
{
    private sealed record Actor(AuditSource Source, long? Id, string? Name, string? Email, bool IsSuperAdmin);

    private Actor _actor = new(AuditSource.WORKER, null, null, null, false);

    public long? ActorId => _actor.Id;
    public string? ActorName => _actor.Name;
    public string? ActorEmail => _actor.Email;
    public bool IsSuperAdminActor => _actor.IsSuperAdmin;
    public AuditSource Source => _actor.Source;
    public string? HttpMethod { get; private set; }
    public string? Path { get; private set; }
    public string? IpAddress { get; private set; }
    public string? UserAgent { get; private set; }
    public string? TraceId { get; private set; }

    public IDisposable Use(AuditSource source, long? actorId = null, string? actorName = null, string? actorEmail = null,
        bool isSuperAdmin = false)
    {
        var previous = _actor;
        _actor = new Actor(source, actorId, actorName, actorEmail, isSuperAdmin);
        return new Restore(this, previous);
    }

    /// <summary>Sets the request of the scope (see <see cref="AuditContextMiddleware"/>).</summary>
    internal void SetRequest(string method, string path, string? ip, string? userAgent, string? traceId)
    {
        HttpMethod = method;
        Path = path;
        IpAddress = ip;
        UserAgent = userAgent;
        TraceId = traceId;
    }

    /// <summary>Sets the authenticated user of an HTTP request (source API).</summary>
    internal void SetUser(long? id, string? name, string? email, bool isSuperAdmin)
        => _actor = new Actor(AuditSource.API, id, name, email, isSuperAdmin);

    private sealed class Restore(AuditContext context, Actor previous) : IDisposable
    {
        public void Dispose() => context._actor = previous;
    }
}
