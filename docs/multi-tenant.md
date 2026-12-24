# Multi-tenancy — specification

Implementation spec for turning Torii into a multi-tenant platform: several legal entities
(**tenants**: S2i Evolution, Sportz…) share one deployment, each with its own customers, teams,
tickets, projects, configuration and numbering, and with modules (Tickets, Projects, later CMDB…)
switched on per tenant. Tickets stay able to cross tenant boundaries (S2i ↔ Sportz).

This document is written to be implemented as is. Where it says **MUST**, it is a rule the
code enforces (backend first, frontend mirrors it for UX). Anything not covered here is listed
in [Out of scope](#out-of-scope) — do not invent it.

## Context (what already exists)

- `User` (`Models/User.cs`): global account, unique email, `Role` = `USER` | `ADMIN` carried in
  the JWT (`[Authorize(Roles = "ADMIN")]`), approval flow (`AccountStatus`, `/register`).
- `Customer` (`Models/Customer.cs`): global, members through `CustomerMembers` (N-N `User`),
  `ProjectsEnabled` feature flag. Managed by ADMIN (`AdminCustomerController`).
- Tickets: `Ticket` (PK `Number` `TI000001`, global sequence) 1─N `TicketChannel` 1─N
  `ChannelParticipant` N─1 `Customer`. Routing by directed `TicketEdge` (customer → customer).
  Visibility (`TicketManager.QueryVisibleTo`): the user is a member of a customer taking part in
  an exchange channel; each reader only sees their own channels.
- Projects (`docs/projects.md`): `Project` owned by a `Customer`, global codes `PRJ000001` /
  `TA000001`, global `ProjectCategory` managed by ADMIN.
- `InboundMailbox` (global, ADMIN), `Notification` (per user), `StoredFile` + `DiskFileStorage`
  (`yyyy/MM/{guid}` keys under `Storage:Path`), `SingpassConfig` + Singpass sign-in.
- Conventions: README "Adding to the business model" (entities inherit `Entity`, enums in
  `UPPER_SNAKE` stored as strings, managers inherit `ToriManager`, business errors are
  `ToriiException`s → ProblemDetails, everything user-facing in English).

The application is not in production: **no data migration**. The schema starts from a clean
database (the existing migrations are replaced by a new initial one).

## Decisions

| Topic | Decision |
|---|---|
| Name | The legal entity is a **`Tenant`**. `Customer` keeps its name and becomes tenant-local. |
| Accounts | One global `User` per person (unique email), member of any number of tenants. |
| Roles | Platform role `SUPER_ADMIN` (above tenants) + roles **per tenant** (`TENANT_ADMIN`, `PROJECT_MANAGER`, …). |
| Isolation | One database, `TenantId` column on tenant-owned tables, EF Core global query filters fed by the request's tenant context. No schema / database per tenant. |
| Tenant in requests | In the **route** (`/api/t/{tenant}/…`, frontend `/t/{tenant}/…`), not in the JWT. |
| Ticket parties | Channel participants are **parties**: a tenant's **customers** and its internal **teams**. |
| Cross-tenant tickets | A ticket is shared; channels may link parties of different tenants. Each tenant involved gives the ticket **its own number**, and the ticket has a **global reference** common to all of them. |
| Numbering | Tickets, projects and tasks are numbered **per tenant** (`PRJ000001`, `TA000001` restart at 1 in every tenant; tickets `TYY000000` restart at 1 every year in every tenant). |
| Projects | Owned by the tenant, optionally linked to one customer of the tenant. |
| Configuration | Project categories, inbound mailboxes, edges, customers, teams: per tenant. Name uniqueness is per tenant. |
| Features | Enabled **per tenant** only (no per-customer flag). A customer wanting more features becomes a tenant. |
| Files | Stored under a folder per tenant. |
| Singpass | **Removed** entirely. |
| Audit log | Every action (data changes, sign-ins, downloads) traced append-only, readable by **super admins only**. |

## Glossary

| Term | Meaning |
|---|---|
| Platform | The whole deployment, above the tenants. Managed by super admins. |
| Tenant | Legal entity using Torii (S2i Evolution, Sportz). Owns its data, numbering and configuration. |
| Super admin | User with the platform role `SUPER_ADMIN`; sees and manages every tenant. |
| Staff member | User with an active `TenantMember` row in a tenant: works *for* the tenant. |
| Portal user | User who is a member of a customer of the tenant: uses the tenant's portal *as a customer*. A user can be both staff and portal user of the same tenant. |
| Party | Something that takes part in ticket channels: a **customer** or a **team** of a tenant. Has members (users). |
| Team | Internal party of a tenant (e.g. "Support", "Development"), staff members only. |
| Customer | External party of a tenant (its clients), portal users as members. |
| Tenant context | The tenant of the current request (from the route), with the user's access in it. |
| Feature | Module that can be switched on for a tenant: `TICKETS`, `PROJECTS` (later `CMDB`…). |
| Cross-tenant edge | Ticket edge whose source and target parties belong to different tenants. |
| Ticket number | `T26000001`: the ticket's number **in one tenant** (each tenant involved has its own), `T` + year + counter. |
| Ticket reference | `TK26-7K4P-9QXM`: the ticket's **global** identifier, the same for every tenant involved. |

## Business rules

### Tenants

- R1. A `Tenant` has a `Name` (1–128 chars, unique among live tenants, case-insensitive) and a
  `Slug` (2–32 chars, `[a-z0-9-]`, starts with a letter, unique forever — also among deleted
  tenants, since it appears in URLs and bookmarks). The slug is immutable after creation.
- R2. Only super admins create, edit, disable (`IsActive`) and delete (soft) tenants.
- R3. Creating a tenant creates in the same transaction its default team (named after the
  tenant) and enables the features chosen in the request (default: `TICKETS`).
- R4. A disabled or deleted tenant is unreachable to everyone but super admins: its routes
  answer **404**, it is left out of `/api/me`. Its parties can no longer be the target of a new
  channel or edge (**409**); existing cross-tenant channels stay visible to the other side.

### Features

- R5. `Feature` enum: `TICKETS`, `PROJECTS`. A tenant has a set of enabled features
  (`TenantFeature` rows), edited by super admins only.
- R6. An endpoint of a module MUST check that its feature is enabled for the tenant context
  (`[RequireFeature(Feature.PROJECTS)]`, see [Modularity](#modularity)); otherwise **403** with
  `code: FEATURE_DISABLED`. The frontend hides the module's menus (features come from `/api/me`).
- R7. Disabling a feature keeps its data untouched; re-enabling it brings everything back.
- R8. Cross-tenant: a channel between two tenants requires `TICKETS` on both. A party of a tenant
  without `TICKETS` cannot be a participant of a new channel nor of a new edge (**409**).

### Accounts and roles

- R9. A `User` is global: one account per email (existing unique index), whatever the number of
  tenants. Identity (email, password, display name, position, avatar) belongs to the user
  (profile endpoints) and to super admins. A tenant admin sets it only when **creating** an
  account (R13), never afterwards.
- R10. Platform role: `User.IsSuperAdmin` (replaces `UserRole`, which is deleted). Carried in the
  JWT as the role claim `SUPER_ADMIN` (`[Authorize(Roles = "SUPER_ADMIN")]` on platform
  endpoints). The last active super admin cannot lose that status nor be disabled (**409**); a
  super admin cannot demote, disable or delete themself (**409**) — the current ADMIN safeguards,
  moved to super admins.
- R11. Tenant roles (`TenantRole` enum), held by a staff member in one tenant only:

  | Role | Grants | Requires feature |
  |---|---|---|
  | *(staff member, no role)* | Access to the tenant as staff, member of teams, tasks of projects (R31) | — |
  | `TENANT_ADMIN` | Tenant settings: members and roles, teams, customers and their members, intra-tenant edges, inbound mailboxes, project categories | — |
  | `PROJECT_MANAGER` | Create / edit / delete projects, manage project categories | `PROJECTS` |

  A member has 0..N roles (`TenantMemberRole` rows). The role → feature mapping lives in one
  place in code (`TenantRoles.RequiredFeature`). A role whose feature is disabled is kept but
  grants nothing, and cannot be newly assigned (**400**).
- R12. Tenant roles are **not** in the JWT: they are loaded per request with the tenant context,
  so a change applies at once (no token refresh needed).
- R13. A tenant admin adds a staff member **by email**: an existing account is linked (new
  `TenantMember`); an unknown email creates an `ACTIVE` application account with the given
  display name and initial password, then links it. Both answer the same way (`201` + member),
  so the endpoint does not reveal which accounts exist on the platform. Same rule for adding a
  portal user to a customer. Already a member → **409**.
- R14. A tenant admin can disable a member in the tenant (`TenantMember.IsActive`) or remove them
  (soft delete). This only affects that tenant: the account and its other memberships are
  untouched. A tenant admin cannot remove, disable or remove `TENANT_ADMIN` from themself, and the
  last active tenant admin of a tenant cannot lose that status (**409**) — super admins are not
  counted.
- R15. Account requests (`/register`, `PENDING` accounts) are kept and reviewed by **super
  admins** (`ACCOUNT_REQUESTED` notifications go to them). An approved account has no tenant
  until a tenant admin adds it (it signs in and sees "You do not belong to any organization yet").
- R16. Disabling or deleting an account (super admin) revokes its refresh tokens, as today.

### Tenant access and context

- R17. Tenant-scoped endpoints live under `/api/t/{tenant}` (slug). For every such request the
  tenant context is resolved **before** the action: tenant live and active, and the user is
  either a super admin, an active staff member, or a member of a live customer of the tenant.
  Otherwise → **404** (never 403: do not leak the existence of a tenant).
- R18. A **super admin** has, in every tenant, the rights of a `TENANT_ADMIN` (settings,
  members, customers, teams, edges, mailboxes, categories) and of a `PROJECT_MANAGER` when
  `PROJECTS` is on. Ticket conversations keep the party rule (R25): a super admin reads a channel
  only as a member of one of its parties — no exception.
- R19. A **portal user** (customer member, not staff) only reaches the tickets module of the
  tenant, through their customers' channels. Settings, teams, projects and member lists answer
  **404** to them.
- R20. Global endpoints (auth, profile, `/api/me`) have no tenant context. `/api/me` lists the
  tenants the user can reach (R17) with, for each: id, slug, name, enabled features, whether
  the user is staff, their tenant roles, their parties, and the unread notification count.

### Parties: teams and customers

- R21. A `Party` belongs to exactly one tenant and is either a `Team` or a `Customer`
  (`PartyKind`). Members are users (`PartyMembers`, N-N). Names are unique per tenant **and
  kind** among live parties (case-insensitive, **409**), 1–128 chars, trimmed.
- R22. Team members MUST be active staff members of the tenant (**400**). Removing a staff
  member from the tenant removes them from its teams in the same transaction.
- R23. Customer members are portal users: any account (R13). A customer member does not
  become staff.
- R24. Teams and customers are managed by tenant admins. Deleting a party is a soft delete; a
  party referenced by a live edge cannot be deleted (**409**, "delete its edges first"). The
  default team (R3) is an ordinary team afterwards, but the last live team of a tenant cannot be
  deleted (**409**).

### Tickets across tenants

- R25. **Visibility** (replaces `TicketManager.QueryVisibleTo`): in tenant context T, a ticket is
  visible iff it has a live, non-internal channel with a participant party **of T** (live) of
  which the user is a member. The user only sees the channels where one of *their* parties of T
  takes part (as today: the same ticket looks different to each reader). Parties of other
  tenants appear in the channels as `{ party name, tenant name }`.
- R26. **Edges** (`TicketEdge`) now link parties: source party → target party, directed, one live
  edge per pair, no self-edge (existing rules). An **intra-tenant** edge (both parties in T) is
  managed by T's tenant admins. A **cross-tenant** edge is managed by super admins only. Every
  create / forward / open-channel check (`TicketEdgeManager.CanSendAsync`) works on parties and
  does not care whether the edge crosses tenants.
- R27. **Tenant numbers**: the primary key of a ticket is an internal `long Id`, never exposed.
  Each tenant involved in the ticket gets its own number for it (`TenantTicket` row, format
  `TYY000000`, sequence per tenant and per year, R39). A tenant is involved as soon as one of its parties takes part
  in a channel of the ticket (internal threads included). The row is created in the **same
  transaction** as the channel or participant that brings the tenant in: ticket creation (source
  and target tenants), opening a channel, forwarding into a new channel. A tenant never loses its
  number, even when its channels are deleted. In every tenant-scoped route a ticket is identified
  by the tenant's number (`/api/t/sportz/tickets/T26000123`); a number unknown in the tenant, or a
  ticket not visible (R25) → **404**.
- R28. **Global reference**: every ticket also has a **platform-wide reference**, the same for
  every tenant involved, so that tenants can talk about the ticket outside the app (phone, email,
  meetings) with one common identifier.
  - Format `TKYY-XXXX-XXXX`: `YY` = last two digits of the UTC year of the ticket's creation,
    then 8 random characters of the Crockford base32 alphabet (`0-9 A-Z` without `I L O U`),
    grouped by 4. The random part is **not sequential**, so it does not reveal the platform's
    ticket volume to the tenants. Unique index; generated by the app on
    ticket creation (`RandomNumberGenerator`), with a new draw on a unique-index conflict
    (3 attempts, then 500).
  - Given to **every** ticket at creation, even a ticket involving one tenant only (it can
    become cross-tenant later). Immutable, never reused.
  - Input is normalized before lookup: case-insensitive, dashes optional, `TK` prefix optional
    (the year is required), and in the random part `O` read as `0` and `I` / `L` as `1`
    (Crockford rules), so `tk26-7k4p9qxm` and `267K4P9QXM` both find `TK26-7K4P-9QXM`.
  - Every ticket DTO (list, details, task link, notification) returns both `number` (the
    tenant's) and `reference` (global). The ticket list `search` matches the number, the title
    **and** the reference.
  - `GET /api/t/{tenant}/tickets/by-reference/{reference}` → `{ number }` of the ticket in the
    tenant context, **404** when the ticket is not visible there (R25): knowing a reference never
    grants access, and never tells whether the ticket exists in another tenant.
- R29. Example: Sportz's customer *Acme* creates a ticket: reference `TK26-7K4P-9QXM`, Sportz
  number `T26000123`, sent to the team *Sportz Support* (intra-tenant edge). Sportz Support
  forwards it to *S2i Support* (cross-tenant edge Sportz Support → S2i Support): a new channel,
  and S2i gives the ticket its number `T26000045`. Acme sees only its channel with Sportz Support;
  S2i sees only its channel with Sportz Support; Sportz Support sees both. Sportz and S2i (and
  Acme) all see `TK26-7K4P-9QXM` and can quote it to each other.
- R30. Type and priority stay ticket-wide (shared by every tenant involved), as today. Dashboards,
  lists and notifications are computed per tenant context, over the user's parties of that tenant.

### Projects

- R31. A `Project` belongs to a tenant (`TenantId`), optionally linked to one live **customer of
  the same tenant** (`CustomerId`, nullable; **400** otherwise). Visibility (replaces
  `ProjectManager.QueryVisibleTo`): `PROJECTS` enabled for the tenant, project live, user is an
  active **staff member** (or super admin). Portal users never see projects. Otherwise → **404**.
- R32. Every staff member who sees a project works on its tasks as described in `projects.md`
  (R2–R38 there unchanged). Creating, editing (name, category, customer) and deleting a project
  requires `PROJECT_MANAGER` (or super admin) → **403** otherwise.
- R33. `projects.md` R4 becomes: responsibles MUST be active staff members of the tenant at
  assignment time. `GET /members` lists the tenant's active staff members.
- R34. `projects.md` R37 becomes: a task can be created from a ticket visible in the tenant
  context (R25), in any project of the tenant the user sees.
- R35. `ProjectCategory` belongs to a tenant, managed by its `TENANT_ADMIN`s and
  `PROJECT_MANAGER`s. Names are unique per tenant among live categories (case-insensitive).
  A new tenant has no categories; the project creation form says "create a category first" and
  links to the settings when there is none.

### Inbound emails

- R36. An `InboundMailbox` belongs to a tenant, managed by its tenant admins. Its target is a
  live **party of the same tenant** (`TargetPartyId`, usually a team), its default source an
  optional party. The processing rules stay those of the README, with parties in place of
  customers: the sender's party must be allowed by an active edge to the target (cross-tenant
  edges included), replies are matched by the **mailbox tenant's** ticket number (`[T26000123]`)
  or by the global reference (`[TK26-7K4P-9QXM]`, R28), the ticket having to be visible to the
  sender in the mailbox tenant (otherwise the email becomes a new ticket, as today for an unknown
  number).
- R37. The worker processes each mailbox in the tenant context of the mailbox (see
  [Tenant context](#tenant-context)).

### Notifications

- R38. A notification belongs to the recipient **and a tenant** (`Notification.TenantId`): the
  tenant of the recipient's party for ticket notifications, the project's tenant for task
  notifications, `null` for platform notifications (`ACCOUNT_REQUESTED`). The bell lists the
  current tenant's notifications plus the platform ones; `/api/me` gives the unread count of the
  other tenants (shown in the tenant switcher). Links are built with the tenant's slug and
  number.

### Numbering

- R39. Codes are generated by PostgreSQL **per tenant**, in the transaction of the insert,
  6 digits zero-padded, growing beyond 999999 without truncation:
  - tickets (on `TenantTickets`): `T` + `YY` + counter, e.g. `T26000001`. `YY` = last two digits
    of the UTC year when the **tenant gets its number** (R27) — a tenant brought into a 2026
    ticket in 2027 numbers it `T27…`. The counter restarts at 1 every year, per tenant
    (`T27000001` is the first number given in 2027). The year being part of the number, it stays
    unique;
  - projects `PRJ000001` and tasks `TA000001`: one counter per tenant, never restarted (same
    format as today).

  Unique indexes `(TenantId, Number)` / `(TenantId, Code)`. Codes stay immutable and are never
  reused. See [Per-tenant numbering](#per-tenant-numbering). The ticket's global reference (R28)
  is the only platform-wide identifier and its random part is not sequential.

### Files

- R40. Every `StoredFile` has a `TenantId`: the tenant context of the upload (`null` for
  platform files: avatars). Storage keys become `{tenantId}/yyyy/MM/{guid}`
  (`platform/yyyy/MM/{guid}` for avatars), so each tenant's files sit in their own folder.
- R41. Forwarding a file into a channel shared with another tenant only adds a link
  (`ChannelFile`), as today: the bytes stay in the folder of the tenant that uploaded them.
  Downloads still go through a channel the user sees (R25).

### Singpass removal

- R42. Removed: `SingpassConfig`, `AccountType.SINGPASS`, `User.SingpassSubject`,
  `SingpassAuthController`, `AdminSingpassController`, `Services/Singpass/`, `SingpassDtos`,
  `SingpassConfigManager`, the `Singpass:*` settings, the **jose-jwt** package if nothing else
  uses it, the README section and the frontend screens / buttons.

### Audit log

Every action is traced in an append-only audit log, readable by **super admins only**.

- R43. **What is audited**:
  - every **data change** — creation, update and deletion (a soft delete, `IsDeleted` false →
    true, is logged as `DELETED`; a restore as `RESTORED`) of every entity, collected
    automatically from the EF change tracker in `ToriiDbContext.SaveChanges` so no manager can
    forget it. Join rows (members of a party, task responsibles, roles, features) are logged as
    `LINKED` / `UNLINKED` with their keys; a change of bookkeeping columns alone (`UpdatedAt`,
    polling state) is not an action. Bulk updates (`ExecuteUpdate` / `ExecuteDelete`) bypass the
    change tracker: they are kept for technical data (notifications read, tokens revoked — the
    latter audited as `SESSIONS_REVOKED`);
  - **security events** that leave no data trace: `SIGNED_IN`, `SIGN_IN_FAILED` (with the email
    typed, no password), `SIGNED_OUT`, `TOKEN_REFRESHED`, `SESSIONS_REVOKED`, `ACCESS_DENIED`
    (a 403 on a tenant role / feature check);
  - **downloads** of stored content: ticket and task files, raw emails (`FILE_DOWNLOADED`), and
    the time export (`EXPORTED`).

  Reads are **not** audited otherwise (lists, details). Not audited either, being derived or
  technical data: `Notification`, `RefreshToken` rows (covered by the security events),
  `TenantCounter`, `InboundEmail` polling state (`LastPolledAt`…), and the audit log itself.
- R44. **Entry** (`AuditLog`): `OccurredAt` (UTC), `ActorId` (null = system or anonymous),
  `ActorName` / `ActorEmail` (copied: they stay readable after the account changes),
  `IsSuperAdminActor`, `Source` (`API`, `INBOUND_EMAIL` — an email processed on behalf of its
  sender —, `WORKER`, `SEED`), `TenantId` + `TenantSlug` (tenant context, null for platform
  actions), `Action`, `EntityType` (e.g. `Project`), `EntityId` (the key as text), `EntityLabel`
  (a readable label when cheap: a project code, a ticket reference, a user email…), `Changes`
  (JSON: `{ field: { from, to } }` for an update, the values for a creation / deletion),
  `HttpMethod`, `Path`, `IpAddress`, `UserAgent`, `TraceId`.
- R45. **Sensitive values are never stored**: `PasswordHash`, `ProtectedSecret` (mailbox
  secrets), token values, Data Protection payloads — their change is recorded as `"(changed)"`.
  Long texts (message / comment / description HTML) are cut to 2 000 characters.
- R46. **Append-only**: no API updates or deletes an entry. Entries keep no foreign key (ids
  are plain values), so deleting or anonymizing data never removes its history. A PostgreSQL
  trigger rejects `UPDATE` / `DELETE` on `AuditLogs`, except for the retention purge.
- R47. **Retention**: `Audit:RetentionDays` (default 365, `0` = keep forever); a daily
  background job purges older entries (the purge is logged as one `AUDIT_PURGED` entry).
- R48. **Atomicity**: data-change entries are written in the **same transaction** as the change:
  if the audit row cannot be written, the change fails (no unaudited change). Security events
  and downloads are written on their own (a failure is logged by Serilog, never blocks the user).
- R49. **Access**: `/api/platform/audit-logs` (`SUPER_ADMIN`) only; tenant admins and every
  tenant route get nothing (the audit log is platform data, not tenant-owned: it is not exposed
  under `/api/t/{tenant}`). Super admin actions done under `Bypass()` are audited like the others.

## Isolation

### Tenant context

`ITenantContext` (scoped service, `Services/Tenancy/`):

```
long? TenantId            // null = no tenant resolved
Tenant? Tenant
long UserId
bool IsSuperAdmin
bool IsStaff
IReadOnlySet<TenantRole> Roles      // effective: roles whose feature is enabled (+ super admin, R18)
IReadOnlySet<Feature> Features
IReadOnlySet<long> PartyIds         // the user's live parties of the tenant
bool HasRole(TenantRole role)
bool HasFeature(Feature feature)
```

- Resolved by an endpoint filter / middleware (`TenantContextMiddleware`) for routes having a
  `{tenant}` value: one query loads the tenant, the user's `TenantMember` + roles and party ids
  (indexes on `TenantMembers (TenantId, UserId)` and `PartyMembers (UserId)`). R17 failure → 404.
- `ToriController` gets `CurrentTenant` (the context). Managers receive the context through DI
  instead of passing `userId` / `tenantId` everywhere.
- Background work (inbound email worker) sets the context explicitly:
  `tenantContext.Enter(tenantId, actingUserId)` for the duration of one mailbox.

### Global query filters

- Tenant-owned entities implement `ITenantOwned { long TenantId { get; set; } }` (base class
  `TenantEntity : Entity, ITenantOwned`). `ToriiDbContext` (which receives `ITenantContext`)
  applies to **every** `ITenantOwned` entity, in a loop in `OnModelCreating`:
  `e => e.TenantId == _tenant.TenantId`. With no tenant resolved (`TenantId == null`) the filter
  matches **nothing** (fail closed).
- Tenant-owned (filtered): `TenantMember`, `InboundMailbox`, `InboundEmail`, `ProjectCategory`,
  `Project`, `ProjectTask`, `TaskCategory`, `TaskFolder`, `TimeEntry`, `TaskComment`, `TaskFile`,
  `TaskActivity`. The `TenantId` of child tables (tasks, comments…) is denormalized on purpose:
  every `DbSet` queried directly is then filtered, without relying on the parent's navigation.
- **Not** filtered (shared across tenants or platform-level): `Tenant`, `TenantFeature`, `User`,
  `RefreshToken`, `Ticket`, `TicketChannel`, `ChannelParticipant`, `TicketMessage`,
  `TicketActivity`, `ChannelFile`, `StoredFile`, `TicketEdge`, `Notification` (filtered by
  hand: `UserId` + `TenantId`). Access to these MUST go through the visibility queries (R25,
  edge managers) — never a raw `DbSet` in a controller.
- `Party` and `TenantTicket` carry a `TenantId` but are **not** filtered either (decision taken
  during the implementation): parties of other tenants show up in shared channels, cross-tenant
  edges and notifications, and a filtered required navigation (`ChannelParticipant.Party`) would
  silently drop them; bringing another tenant into a channel writes that tenant's
  `TenantTicket`. Their managers (`PartyManager`, `TicketManager`, `TicketEdgeManager`) filter on
  the tenant and on `ITenantContext.PartyIds` explicitly.
- Platform managers (super admin: tenants, users, cross-tenant edges) use
  `IgnoreQueryFilters()` explicitly; it MUST NOT appear in tenant-scoped managers.

### Write guard

`ToriiDbContext.SaveChanges` / `SaveChangesAsync` run a guard (`GuardTenantWrites`):

- on insert of an `ITenantOwned` entity with `TenantId == 0`, sets it from the context (no
  context → throws `InvalidOperationException`);
- on insert or update where `TenantId` differs from the context, throws (a bug, never a user
  error) — except in platform managers, which open a `TenantContext.Bypass()` scope.

Tenant-consistency of foreign keys that the filter cannot see (a project's customer, a mailbox's
target party, a team member) is checked by the managers (R22, R31, R36) and returns **400**.

### Per-tenant numbering

- Table `TenantCounters (TenantId, Name, Year, LastValue)` (PK `(TenantId, Name, Year)`,
  `Name` ∈ `TICKET`, `PROJECT`, `TASK`; `Year` = the 4-digit UTC year for `TICKET`, `0` for the
  counters that never restart).
- SQL function `next_tenant_value(tenant_id bigint, counter text, year int) RETURNS bigint`:
  `INSERT … VALUES (tenant_id, counter, year, 1) ON CONFLICT (TenantId, Name, Year) DO UPDATE
  SET LastValue = TenantCounters.LastValue + 1 RETURNING LastValue`. The row lock serializes
  concurrent inserts of one tenant only; a rolled-back transaction gives its number back. A new
  year simply starts a new row at 1.
- A default value cannot read another column, so the code is set by a `BEFORE INSERT` trigger
  on each table, formatting the value:
  - `TenantTickets` (`set_tenant_ticket_number()`): `y := extract(year from now() at time zone
    'utc')`, `n := next_tenant_value(NEW."TenantId", 'TICKET', y)`,
    `NEW."Number" := 'T' || lpad((y % 100)::text, 2, '0') || lpad(n::text, greatest(6, length(n::text)), '0')`;
  - `Projects` / `ProjectTasks`: `'PRJ'` + the `PROJECT` counter (year 0), same padding
    (`'TA'` / `'TASK'` for tasks).

  `lpad` alone would truncate past 999999: the padding is always `greatest(6, length(n))`.

  EF keeps the current pattern: private setter, `ValueGeneratedOnAdd()`, the value is read back
  through `RETURNING`.
- The reference's year (R28) comes from the same UTC clock, taken by the app (`DateTime.UtcNow`)
  when the ticket is created.
- The global sequences and functions `TicketNumbers` / `next_ticket_number()`, `ProjectCodes` /
  `next_project_code()`, `TaskCodes` / `next_task_code()` are removed.

## Modularity

- `Feature` enum + `[RequireFeature(Feature.X)]` attribute (endpoint filter, reads
  `ITenantContext`; 403 `FEATURE_DISABLED`, R6) on every controller of a module, and
  `[TenantRole(TenantRole.X)]` for role checks (403). Super admin rules (R18) are applied by the
  context, not by each check.
- Each module registers itself with an extension method in `Program.cs`
  (`builder.Services.AddTicketsModule()`, `AddProjectsModule()`): its managers, workers and
  options. The platform layer (tenancy, accounts, auth, files, notifications) never depends on a
  module; a module may depend on the platform and, explicitly, on another module (Projects →
  Tickets for R34, only through `TicketManager`'s public methods).
- New code goes into folders per area (`Controllers/Tickets`, `Managers/Projects`…). Moving
  the existing files is allowed but not required by this spec.
- Adding a module = a `Feature` value + its tenant roles in `TenantRoles` + its controllers
  marked `[RequireFeature]` + its menus gated on the feature in the frontend.

## Data model

New or changed entities. Tables in plural; `TenantEntity` = `Entity` + `TenantId` (index,
FK `Restrict`).

```
Tenant 1─N TenantFeature
Tenant 1─N TenantMember N─1 User ── 1─N TenantMemberRole
Tenant 1─N Party (Team | Customer) ── N─N User via PartyMembers
Party  1─N TicketEdge (source) / 1─N TicketEdge (target)
Ticket 1─N TenantTicket N─1 Tenant
Ticket 1─N TicketChannel 1─N ChannelParticipant N─1 Party
Tenant 1─N ProjectCategory, Project (N─1 Customer?), InboundMailbox (N─1 Party target)
```

**`Tenant`** — `Entity`. `Name` (128), `Slug` (32, unique index on `lower(Slug)`, **not**
filtered on `IsDeleted`), unique index `lower(Name)` filtered on `IsDeleted = false`.

**`TenantFeature`** — composite key `(TenantId, Feature)`. Not an `Entity` (removing the row
disables the feature).

**`TenantMember`** — `TenantEntity`. `UserId`. Unique index `(TenantId, UserId)` filtered on
`IsDeleted = false`. `IsActive` = active in this tenant.

**`TenantMemberRole`** — composite key `(TenantMemberId, Role)`. Not an `Entity`.

**`Party`** — `TenantEntity`, TPH with discriminator `Kind` (`PartyKind`: `TEAM`,
`CUSTOMER`); classes `Team : Party`, `Customer : Party`. `Name` (128). Unique index
`(TenantId, Kind, lower(Name))` filtered on `IsDeleted = false`. Members through `PartyMembers
(PartyId, UserId)` (index on `UserId`). `Customer.ProjectsEnabled` is removed.

**`TicketEdge`** — `SourcePartyId`, `TargetPartyId` (instead of the customer ids), same unique
index / check constraint. Not tenant-owned (a cross-tenant edge belongs to both).
Index on `TargetPartyId`.

**`Ticket`** — PK `Id` (`long`, identity) instead of `Number`. `Reference` (14, `TKYY-XXXX-XXXX`,
unique index, set by the app on creation, private setter after that, R28). `Title`, `Type`, `Priority`,
`CreatedById`, `CreatedAt` unchanged. `TicketChannel.TicketId` replaces `TicketNumber`, and so
for every table referencing a ticket (`Notification.TicketId`, `ProjectTask.TicketId`,
`InboundEmail.TicketId`…).

**`TenantTicket`** — `TenantEntity`-like but not soft-deleted: `TenantId`, `TicketId`, `Number`
(16, trigger-generated). Unique `(TenantId, Number)` and `(TenantId, TicketId)`.

**`ChannelParticipant`** — composite key `(TicketChannelId, PartyId)`.

**`Project`** — `TenantEntity`. `Code` per tenant (unique `(TenantId, Code)`), `CustomerId`
nullable, `CategoryId`. `ProjectTask` — `TenantEntity`, `Code` per tenant. `TaskCategory`,
`TaskFolder`, `TimeEntry`, `TaskComment`, `TaskFile`, `TaskActivity` get `TenantId` (TaskActivity
and the non-`Entity` tables get the column, not the base class).

**`ProjectCategory`** — `TenantEntity`, unique `(TenantId, lower(Name))` filtered on
`IsDeleted = false`.

**`InboundMailbox`** — `TenantEntity`, `TargetPartyId`, `DefaultSourcePartyId?`.
`InboundEmail` — gets `TenantId`.

**`Notification`** — `TenantId` nullable, index `(UserId, TenantId, ReadAt, CreatedAt)`.

**`StoredFile`** — `TenantId` nullable (null = platform file).

**`User`** — `IsSuperAdmin` (bool) instead of `Role`; `SingpassSubject` removed; `Customers`
navigation replaced by `Parties`.

**`TenantCounters`** — see [Per-tenant numbering](#per-tenant-numbering).

**`AuditLog`** — not an `Entity`, not tenant-owned (R43–R49): `Id` (bigint identity),
`OccurredAt`, `ActorId?`, `ActorName?`, `ActorEmail?`, `IsSuperAdminActor`, `Source`
(`AuditSource`), `TenantId?`, `TenantSlug?`, `Action` (`AuditAction`), `EntityType?` (64),
`EntityId?` (64), `EntityLabel?` (256), `Changes` (`jsonb`), `HttpMethod?`, `Path?` (512),
`IpAddress?` (64), `UserAgent?` (512), `TraceId?` (128). No foreign keys. Indexes:
`OccurredAt` (descending scans), `(TenantId, OccurredAt)`, `(ActorId, OccurredAt)`,
`(EntityType, EntityId)`. Trigger `TR_AuditLogs_AppendOnly` rejects updates and deletes unless the
session sets `torii.audit_purge = 'on'` (the retention job only).

**Removed**: `UserRole`, `SingpassConfig`, the global code sequences / functions.

**Seed**: `AdminSeeder` creates the first **super admin** (`Seed:Admin` section unchanged).
No tenant is seeded: the super admin creates S2i Evolution from the platform screens.

## API

### Route layout

| Prefix | Scope | Auth |
|---|---|---|
| `/api/auth`, `/api/profile`, `/api/me`, `/api/users/{id}/avatar` | Global | as today |
| `/api/platform/…` | Super admin screens | `SUPER_ADMIN` |
| `/api/t/{tenant}/…` | Tenant context (R17) | Bearer + tenant access |
| `/api/t/{tenant}/settings/…` | Tenant administration | `TENANT_ADMIN` (R18) |

Existing tenant-scoped routes move under `/api/t/{tenant}` unchanged otherwise:
`/api/tickets/…` → `/api/t/{tenant}/tickets/…`, `/api/projects/…` →
`/api/t/{tenant}/projects/…`, `/api/dashboard` likewise. Ticket routes use the tenant number
(R27). `channelId` / `partyId` values stay global ids, always checked against the context.
Notifications are served on both `/api/t/{tenant}/notifications` (the tenant's + the platform
ones, R38) and `/api/notifications` (platform ones only, e.g. for a super admin outside any
tenant).

### `/api/me`

`GET /api/me` → `MeDto { user, isSuperAdmin, tenants: MeTenantDto[] }`,
`MeTenantDto { id, slug, name, features, isStaff, roles, parties: PartyRefDto[], unreadNotifications }`
(R20). The frontend calls it at startup and after switching tenant.

### Platform (`/api/platform`, `SUPER_ADMIN`)

| Method | Route | Body / result |
|---|---|---|
| GET | `/tenants?search=&page=&pageSize=` | `PagedResult<TenantListItemDto>` `{ id, slug, name, isActive, features, memberCount, createdAt }` |
| POST | `/tenants` | `{ name, slug, features, firstAdminEmail?, firstAdminDisplayName?, firstAdminPassword? }` → 201 `TenantDto` (R3; optional first tenant admin, R13 rules) |
| GET / PUT / DELETE | `/tenants/{id}` | Details / update `{ name, isActive }` / soft delete |
| PUT | `/tenants/{id}/features` | `{ features: Feature[] }` → `TenantDto` |
| GET / POST | `/edges` | Cross-tenant edges (filter `?tenantId=`) / create `{ sourcePartyId, targetPartyId }` (400 when both parties are in the same tenant) |
| PUT / DELETE | `/edges/{id}` | `{ isActive }` / soft delete |
| GET | `/users?search=&activeOnly=&take=` | All accounts, with their tenants |
| GET / POST / PUT / DELETE | `/users/{id}` | As today's `/api/admin/users`, `role` replaced by `isSuperAdmin` (R10) |
| GET / POST | `/account-requests…` | Today's `/api/admin/account-requests` (R15) |
| GET | `/audit-logs?from=&to=&tenantId=&actorId=&action=&entityType=&entityId=&source=&search=&page=&pageSize=` | `PagedResult<AuditLogListItemDto>`, newest first (`search` matches the actor, the label and the path; `pageSize` max 200) — R49 |
| GET | `/audit-logs/{id}` | `AuditLogDto` with `changes` and the request details |
| GET | `/audit-logs/export?…` | Same filters, CSV download (100 000 lines max) |

The super admin reaches any tenant's settings through the tenant routes (R18); the platform API
only covers what is above tenants.

### Tenant settings (`/api/t/{tenant}/settings`, `TENANT_ADMIN`)

| Method | Route | Body / result |
|---|---|---|
| GET / PUT | `/` | Tenant `{ name }` (slug and features read-only) |
| GET | `/members?search=` | `TenantMemberDto[]` `{ id, user: UserRefDto, email, isActive, roles, teams: PartyRefDto[] }` |
| POST | `/members` | `{ email, displayName?, password?, roles }` → 201 `TenantMemberDto` (R13; `displayName` + `password` required only to create an account, 400 otherwise) |
| PUT | `/members/{id}` | `{ isActive, roles }` (R11, R14) |
| DELETE | `/members/{id}` | 204 (R14, R22) |
| GET / POST | `/teams` | List `{ id, name, memberCount }` / create `{ name }` |
| GET / PUT / DELETE | `/teams/{id}` | Details + members / rename / delete (R24) |
| POST / DELETE | `/teams/{id}/members[/{userId}]` | `{ userId }` (staff only, R22) / remove |
| GET / POST | `/customers` | List / create `{ name }` |
| GET / PUT / DELETE | `/customers/{id}` | Details + members / rename / delete (R24) |
| POST | `/customers/{id}/members` | `{ email, displayName?, password? }` (R13) |
| DELETE | `/customers/{id}/members/{userId}` | 204 |
| GET / POST | `/edges` | Edges touching the tenant (cross-tenant ones read-only, flagged) / create an intra-tenant edge `{ sourcePartyId, targetPartyId }` (400 when a party is foreign) |
| PUT / DELETE | `/edges/{id}` | Intra-tenant only (403 on a cross-tenant edge) |
| … | `/inbound-mailboxes…` | Today's `/api/admin/inbound-mailboxes` endpoints, `targetPartyId` / `defaultSourcePartyId` instead of the customer ids |

Project categories move to `/api/t/{tenant}/projects/categories` (`TENANT_ADMIN` or
`PROJECT_MANAGER`, `[RequireFeature(PROJECTS)]`), same body as today's admin endpoints.

### Tickets and projects

Same endpoints as the README and `projects.md`, under `/api/t/{tenant}`, with:

- `sourceCustomerId` / `targetCustomerId` → `sourcePartyId` / `targetPartyId` (send options,
  create, open channel, forward); `/send-options` returns the user's parties of the tenant and,
  for each, the targets allowed by active edges (foreign targets as `{ party, tenant }`);
- `POST /internal/{customerId}/messages` → `/internal/{partyId}/messages`;
- projects: `customerId` optional on create / update, `PROJECT_MANAGER` on create / update /
  delete (R32), `GET /projects` filter `customerIds` kept;
- `GET /api/t/{tenant}/tickets/{number}/task` per R34;
- every ticket DTO carries `reference` next to `number`, and
  `GET /api/t/{tenant}/tickets/by-reference/{reference}` resolves a reference (R28).

### Errors

| Case | Status |
|---|---|
| Unknown / disabled tenant, no access to the tenant (R17), portal user on a staff route (R19) | 404 |
| Ticket / project / party / member not in the tenant context | 404 |
| Feature disabled | 403 `FEATURE_DISABLED` |
| Missing tenant role, editing a cross-tenant edge as tenant admin | 403 |
| Foreign party / customer / user where a tenant-local one is required, role whose feature is off | 400 |
| Duplicate slug / name, already a member, party in use by an edge, last team, last tenant admin, last super admin, target tenant without `TICKETS` | 409 |

## Frontend (ToriiFrontend)

- Routes move under `/t/:tenant/…` (`/t/sportz/tickets/T26000123`, `/t/s2i/projects/PRJ000004`).
  The root `/` redirects to the last tenant used (`localStorage`) or the first of `/api/me`; no
  tenant → "You do not belong to any organization yet" page.
- **Tenant switcher** in the header: the user's tenants with their unread counts (R38); hidden
  with a single tenant. Switching keeps the section when it exists in the target tenant.
- An `HttpInterceptor` is **not** used to inject the tenant: services build URLs from the active
  route's slug, so two tabs on two tenants work side by side.
- Menus are built from `MeTenantDto`: Tickets (`TICKETS`), Projects (`PROJECTS` + staff),
  Settings (`TENANT_ADMIN` or super admin), Platform (super admin, outside the tenant routes,
  `/platform/…`).
- Tenant settings screens: General, Members (roles as chips, teams), Teams, Customers (members),
  Edges (cross-tenant ones read-only with a "managed by the platform" hint), Inbound mailboxes,
  Project categories (also reachable from Projects for project managers).
- Platform screens: Tenants (create with features and first admin, features toggles,
  enable / disable), Cross-tenant edges, Users, Account requests — the current admin screens moved
  and reworked — and **Audit log** (filters by period, tenant, actor, action, entity; a side panel
  shows an entry's field changes as a before / after table; CSV export). Also linked from a user's
  and a tenant's details (pre-filtered).
- Ticket screens show foreign parties as "Party · Tenant" with a distinct badge.
- The ticket details header shows the tenant number and, next to it, the global reference with a
  copy button and an info hint ("Common reference shared with every organization on this
  ticket"). The search field accepts a reference; a reference pasted in the global search opens
  the ticket through `by-reference` (R28).
- Singpass buttons and the Singpass admin screen are removed.

## Impact on existing code

Checklist of what changes, to not forget any piece:

- `User`, `UserRole` (deleted), `TokenService` (role claim `SUPER_ADMIN` only), `AuthService`,
  `AdminSeeder`, every `[Authorize(Roles = "ADMIN")]`.
- `Customer` → `Party` / `Team` / `Customer`; `CustomerManager`, `AdminCustomerController`,
  `CustomerDtos`.
- `TicketManager` (all partial files), `TicketEdgeManager`, `TicketController`,
  `TicketTaskController`, `DashboardController`, `TicketDtos`, `TicketEdgeDtos`: parties, ticket
  `Id` + tenant numbers, R25 visibility.
- `ProjectManager` (R31–R32), `TaskManager` (R33–R34, codes per tenant), `ProjectCategoryManager`
  (per tenant), `ProjectController` and siblings, `ProjectDtos`.
- `InboundMailboxManager`, `Services/InboundMail/*` (tenant context per mailbox, parties, tenant
  number in reply detection).
- `NotificationManager`, `NotificationController` (tenant).
- `DiskFileStorage.SaveAsync` gets the tenant (`SaveAsync(long? tenantId, Stream, ct)`), and all
  its callers.
- `ToriiDbContext`: new entities, filters, triggers, counters, removal of the global sequences.
- `ToriController.CurrentTenant`, `Program.cs` (tenant middleware, modules, removal of Singpass).
- Singpass (R42). README: sections Authentication, Tickets, Inbound emails, Administration,
  Structure rewritten; `projects.md` amended by R31–R35.
- Audit log (R43–R49): `ToriiDbContext.SaveChanges` (change collector, before the guard
  returns), an `IAuditContext` scoped service (actor, source, request details, filled by a
  middleware and by the inbound email worker / seeder), `AuthService` (security events), the file
  download actions and the export (`FILE_DOWNLOADED` / `EXPORTED`), the authorization attributes
  (`ACCESS_DENIED`), a retention `BackgroundService`, `AuditLogManager` +
  `PlatformAuditLogController`.

## Implementation order

1. Platform layer: `Tenant`, `TenantFeature`, `TenantMember(+Role)`, `IsSuperAdmin`,
   `ITenantContext` + middleware, query filters, write guard, counters, `/api/me`, platform
   tenants API. Singpass removal.
2. Parties: `Team` / `Customer`, tenant settings (members, teams, customers).
3. Tickets: parties as participants, edges (intra + cross-tenant), `TenantTicket`, visibility,
   routes under `/t/{tenant}`, notifications, files per tenant, inbound mailboxes.
4. Projects: tenant ownership, optional customer, `PROJECT_MANAGER`, categories per tenant,
   codes per tenant.
5. Audit log (backend): `AuditLog` + migration (append-only trigger), automatic data-change
   entries in `SaveChanges`, security events, downloads, retention job, platform API (R43–R49).
6. Frontend: tenant routes and switcher, settings and platform screens (audit log included),
   then each module.

## Decisions to confirm

- R18: a super admin manages every tenant but does **not** read ticket conversations unless
  member of a party (same "no exception" rule as today's ADMIN). Same for tenant admins: they see
  the channels of the teams they belong to only.
- R26: cross-tenant edges are created by super admins only (no self-service between tenants).
- R31: every staff member sees every project of the tenant (no per-project membership).
- R15: self-registration is kept, approved at platform level.
- R43: reads are not audited (only data changes, security events and downloads); `SIGN_IN_FAILED`
  keeps the email typed. R47: 365 days of retention by default.

## Out of scope

- Per-project membership / access lists; projects visible to portal users.
- Self-service partnerships between tenants (invitations, consent of both tenant admins).
- Tenant branding (logo, colours), custom domains or subdomains, per-tenant sign-in page.
- Invitation emails and password-reset emails (no outbound email yet): accounts created by a
  tenant admin get an initial password communicated out of band.
- Billing, plans, quotas (storage, users) per tenant.
- Hard deletion / export of a tenant's data; moving a project or a party between tenants.
- Turning a customer into a tenant automatically (done by hand: create the tenant, add the
  cross-tenant edge).
- PostgreSQL row-level security as a second isolation layer.
- Several databases or schemas per tenant.
- The CMDB module and any other future module (only the extension point is specified).
- Per-tenant customization of statuses, ticket types or priorities.
- An audit log visible to tenant admins, auditing of reads, alerts on audit events, shipping the
  audit log to an external SIEM.
