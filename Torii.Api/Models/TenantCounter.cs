namespace Torii.Api.Models;

/// <summary>
/// Per-tenant code counter, incremented by the <c>next_tenant_value()</c> SQL function in the
/// transaction of the insert (row lock: concurrent inserts of one tenant are serialized, a
/// rollback gives the value back). <see cref="Year"/> is the UTC year for the yearly ticket
/// counter, 0 for the counters that never restart.
/// </summary>
public class TenantCounter
{
    public long TenantId { get; set; }

    /// <summary>One of <see cref="TenantCounters"/>.</summary>
    public string Name { get; set; } = null!;

    public int Year { get; set; }

    public long LastValue { get; set; }
}

/// <summary>Counter names of <see cref="TenantCounter"/>.</summary>
public static class TenantCounters
{
    public const string Ticket = "TICKET";
    public const string Project = "PROJECT";
    public const string Task = "TASK";
}
