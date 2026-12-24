namespace Torii.Api.Models;

/// <summary>Kind of <see cref="Party"/> (TPH discriminator).</summary>
public enum PartyKind
{
    /// <summary>Internal team of the tenant: staff members only.</summary>
    TEAM,

    /// <summary>External customer of the tenant: portal users.</summary>
    CUSTOMER,
}

/// <summary>
/// Something that takes part in ticket channels: a <see cref="Team"/> or a <see cref="Customer"/>
/// of one tenant, with its member users. Names are unique per tenant and kind among live parties.
/// <para>
/// Deliberately <b>not</b> <see cref="ITenantOwned"/> (no tenant query filter): parties of other
/// tenants show up in shared channels and cross-tenant edges, and a filtered required navigation
/// would silently drop them. Managers filter on <see cref="TenantId"/> explicitly.
/// </para>
/// </summary>
public abstract class Party : Entity
{
    public long TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;

    public string Name { get; set; } = null!;

    /// <summary>Discriminator, set by EF from the concrete type.</summary>
    public PartyKind Kind { get; private set; }

    /// <summary>Member users (N-N through the PartyMembers table).</summary>
    public ICollection<User> Members { get; set; } = [];

    /// <summary>Ticket channels this party takes part in.</summary>
    public ICollection<ChannelParticipant> ChannelParticipations { get; set; } = [];
}

/// <summary>Internal team of a tenant ("Support", "Development"…); members are staff members of the tenant.</summary>
public class Team : Party;

/// <summary>External customer of a tenant; its members are the portal users of the tenant.</summary>
public class Customer : Party
{
    /// <summary>
    /// Feature flag: members of this customer see the Projects menu and can manage projects.
    /// Transitional until projects belong to the tenant (phase 4 of docs/multi-tenant.md).
    /// </summary>
    public bool ProjectsEnabled { get; set; }
}
