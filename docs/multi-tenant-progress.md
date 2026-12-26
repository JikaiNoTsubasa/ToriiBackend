# Multi-tenancy — implementation progress

Working log of the implementation of [`multi-tenant.md`](multi-tenant.md) (the spec: rules
R1–R49 are referenced below). Branch `feature/archi-multi-client` in both repositories.
Update this file at the end of every work session: it is the entry point to resume.

**Conventions kept during the work**

- One EF migration per phase is **prepared** (generated + reviewed, special SQL added by hand)
  but **never applied** by the developer agent: `dotnet ef database update` is run by the user.
  See [Database](#database).
- No test is written or run by the developer agent. Every step ends with a green `dotnet build`;
  new queries are checked offline with `ToQueryString()` (throwaway console project, no database).
- Commits list the steps of the phase they contain.

## Status

| Phase (spec "Implementation order") | Backend | Frontend |
|---|---|---|
| 1. Platform layer (tenants, features, members + roles, super admin, tenant context, query filters, write guard, counters, `/api/me`, platform tenants API, Singpass removal) | **Done** | **Done** (6a, 6e) |
| 2. Parties (`Team` / `Customer`, tenant settings for teams and customers) | **Done** | **Done** (6d) |
| 3. Tickets (parties as participants, edges, `TenantTicket` + reference, visibility, `/t/{tenant}` routes, notifications, files per tenant, inbound mailboxes) | **Done** (see gaps) | **Done** (6b, 6d, 6f) |
| 4. Projects (tenant ownership, optional customer, `PROJECT_MANAGER`, categories, codes per tenant) | **Done** | **Done** (6c, 6d) |
| 5. Audit log (R43–R49: automatic data-change entries, security events, downloads, retention, platform API) | **Done** | **Done** (6e) |
| 6. Frontend (tenant routes and switcher, settings and platform screens incl. audit log, modules) | — | **Done** |

## Phase 1 — done (2026-12-24)

- **Models**: `Tenant`, `TenantFeature` + `Feature` enum (`TICKETS`, `PROJECTS`), `TenantMember`
  + `TenantMemberRole` + `TenantRole` enum (`TENANT_ADMIN`, `PROJECT_MANAGER`) and
  `TenantRoles.RequiredFeature` / `IsAvailable` (R11), `TenantCounter` + `TenantCounters` names
  (R39), `ITenantOwned` / `TenantEntity` (base of tenant-owned rows), `PlatformRoles.SuperAdmin`.
- **`User.IsSuperAdmin`** replaces `UserRole` (deleted). JWT: role claim `SUPER_ADMIN` only for
  super admins (`TokenService`); tenant roles are never in the token (R12).
- **Tenant context** (`Services/Tenancy/`):
  - `ITenantContext` / `TenantContext` (scoped): tenant id, slug, name, user, `IsSuperAdmin`,
    `IsStaff`, `IsPortalUser`, `PartyIds`, effective `Roles` (super admins get every role whose
    feature is on, R18), `Features`, `Bypass()` scope for platform managers.
  - `TenantContextResolver`: `ResolveAsync(slug, userId)` (R17, 404 when unreachable; super
    admins reach disabled tenants), `EnterSystemAsync(tenantId)` (background work, no user),
    `ActAsAsync(tenantId, userId)` (acts as a user until disposed, e.g. an email's sender).
  - `TenantContextFilter`: global MVC resource filter, resolves the context for every route
    with a `{tenant}` value (registered in `Program.cs` → `AddControllers`).
  - Attributes `[RequireFeature(Feature.X)]` (403 `FEATURE_DISABLED`,
    `FeatureDisabledException`), `[RequireTenantRole(...)]` (403), `[RequireStaff]` (404, R19).
  - `ToriController.CurrentTenant`.
- **Isolation** (`ToriiDbContext`): the context receives `ITenantContext`; every root
  `ITenantOwned` entity gets the query filter `bypassed || TenantId == CurrentTenantId`
  (built as an expression on the concrete type; verified with `ToQueryString()`: no tenant →
  no row, tenant 42 → `"TenantId" = @p`), FKs to `Tenant` forced to `Restrict`.
  `SaveChanges` / `SaveChangesAsync` run `GuardTenantWrites` (sets `TenantId` on insert, throws
  on a cross-tenant write or a tenant change, skipped under `Bypass()`).
- **Platform API** (`SUPER_ADMIN`): `/api/platform/tenants` (paged list, get, create with
  features + optional first tenant admin, update, `PUT /{id}/features`, soft delete),
  `/api/platform/users` (former `/api/admin/users`, `isSuperAdmin`, `tenantCount`, R10),
  `/api/platform/account-requests` (former `/api/admin/account-requests`, R15).
- **Tenant API**: `/api/t/{tenant}/settings` (`GET`/`PUT` name) and `/settings/members` (list,
  get, add by email R13, update `isActive` + roles, remove) with the R14 safeguards.
- **`GET /api/me`** (`MeController`, `TenantManager.GetMeAsync`) (R20).
- **Singpass removed** (R42). `InboundMailbox.TenantId` (Microsoft 365) renamed
  **`MicrosoftTenantId`**.

## Phases 2–3 — done (2026-12-24)

### Decisions taken during the implementation (the spec was updated)

- `Party` and `TenantTicket` carry a `TenantId` but are **not** `ITenantOwned` / filtered: parties
  of other tenants appear in shared channels, cross-tenant edges and notifications (a filtered
  required navigation would drop them silently), and bringing a tenant into a channel writes
  that tenant's number. `PartyManager`, `TicketManager`, `TicketEdgeManager` filter explicitly on
  the tenant and on `ITenantContext.PartyIds`. Spec section "Global query filters" updated.
- Visibility uses `ITenantContext.PartyIds`: the user's live parties of the tenant (their teams
  only as an active staff member, R22; their customers always). Loaded once per request.
- Notifications are served on `/api/t/{tenant}/notifications` (tenant + platform ones) **and**
  `/api/notifications` (platform ones only). Spec "Route layout" updated.
- The ticket reference is drawn by the app and checked before insert (3 draws); the unique
  index stays the authority.

### What exists now

- **Models**: `Party` (abstract, TPH on `Kind` = `PartyKind` `TEAM` / `CUSTOMER`, table
  `Parties`, members through `PartyMembers`), `Team`, `Customer` (keeps `ProjectsEnabled`
  **temporarily**, phase 4 removes it); `ChannelParticipant.PartyId`; `TicketEdge`
  `SourcePartyId` / `TargetPartyId`; `Ticket` with internal `Id` + `Reference` (R28,
  `TicketReferences.Generate` / `TryNormalize`); `TenantTicket` (PK `TenantId, TicketId`,
  `Number` set by trigger); `TicketChannel.TicketId`; `Notification.TenantId` + `TicketId`;
  `ProjectTask.TicketId`; `InboundMailbox : TenantEntity` with `TargetPartyId` /
  `DefaultSourcePartyId`; `InboundEmail : ITenantOwned` + `TicketId`; `StoredFile.TenantId`;
  `User.Parties` (replaces `User.Customers`).
- **Parties** (`PartyManager`, `TenantTeamController`, `TenantCustomerController`):
  `/api/t/{tenant}/settings/teams` and `/settings/customers` (list, get with members, create,
  rename, delete — 409 while an edge uses it, last team kept — members: staff only for teams,
  by email for customers, R21–R24). Default team named after the tenant at creation (R3; the
  first tenant admin joins it). Removing a staff member removes them from the teams (R22).
  `TenantMemberDto.teams`, `MeTenantDto.parties` and `unreadNotifications`, portal users in
  `/api/me` and in the resolver (R17, R19).
- **Edges** (`TicketEdgeManager`): sendable only when both parties and tenants are live, active
  and have `TICKETS` (R4, R8). `/api/t/{tenant}/settings/edges` (intra-tenant CRUD, cross-tenant
  listed read-only, 403 when editing one), `/api/platform/edges` (cross-tenant CRUD, R26),
  `GET /api/platform/tenants/{id}/parties` (to pick parties).
- **Tickets** (`TicketManager.*`, all under `/api/t/{tenant}/tickets`, `[RequireFeature(TICKETS)]`):
  - visibility R25 (`QueryVisible`, `FindVisibleIdAsync(number)`), lists / details / dashboard per
    tenant context; participants carry party kind and tenant (`ChannelParticipantDto`);
  - creation gives the reference and the number of every tenant involved; opening a channel or
    forwarding into a new one brings the target's tenant in (`InvolveTenantsAsync`, R27);
  - `GET /by-reference/{reference}` (R28); list `search` also matches the reference;
  - requests use `sourcePartyId` / `targetPartyId`; internal threads `/internal/{partyId}/messages`;
  - `/api/t/{tenant}/dashboard`, `/api/t/{tenant}/tickets/{number}/task`.
- **Notifications** (`NotificationManager`): one per (recipient, tenant of their party, channel),
  coalesced as before; `TicketNumber` is the notification's tenant number, plus
  `TicketReference`; counterparts exclude the user's own parties in that tenant (R38).
- **Files**: `IFileStorage.SaveAsync(tenantId, …)`, keys `{tenantId}/yyyy/MM/{guid}` or
  `platform/…` (R40); ticket files and raw emails go to the tenant's folder.
- **Inbound emails**: mailboxes are tenant settings (`/api/t/{tenant}/settings/inbound-mailboxes`,
  `TenantInboundMailboxController`); target = a party of the tenant (R36); the worker enters the
  mailbox's tenant (`EnterSystemAsync`), the processor acts as the sender (`ActAsAsync`, rejected
  when they cannot reach the tenant); replies are matched by `[T26000123]` (tenant number) or
  `[TK26-XXXX-XXXX]` (reference).
- Removed: `CustomerManager`, `CustomerDtos`, `AdminCustomerController`,
  `AdminTicketEdgeController`, `AdminInboundMailboxController` (moved to the tenant settings).

## Phase 4 — done (2026-12-24)

- `ProjectCategory`, `Project`, `ProjectTask`, `TaskCategory`, `TaskFolder`, `TimeEntry`,
  `TaskComment`, `TaskFile` are `TenantEntity`, `TaskActivity` is `ITenantOwned`: every project
  query is tenant-filtered by EF and the write guard fills `TenantId` on insert, so the managers
  barely changed (`ProjectTaskResponsible` stays a plain join, reached through its task).
- `ProjectManager.QueryVisible()` (R31): live projects of the tenant, only for staff members /
  super admins while `PROJECTS` is on (empty otherwise, defence in depth behind the attributes).
  `GetScopeAsync(code)` no longer takes the user. `Project.CustomerId` is optional, must be a live
  customer of the tenant (400), and can be changed on update. `Customer.ProjectsEnabled` and
  `GET /projects/access` are gone (features come from `/api/me`).
- Routes under `/api/t/{tenant}/projects…` (`ProjectController`, `ProjectTaskController`,
  `TaskCategoryController`, `TaskFolderController`) with `[RequireStaff]` +
  `[RequireFeature(PROJECTS)]`; create / update / delete of a project need `PROJECT_MANAGER` (R32).
- Responsibles = active staff members of the tenant (`AssignableUsers()`, R33).
- Tasks from tickets (R34): any project of the tenant; one live task per ticket **and tenant**
  (unique `(TenantId, TicketId)`), so each tenant sharing a ticket can link its own task.
- Categories per tenant (R35): `/api/t/{tenant}/projects/categories`
  (`TenantProjectCategoryController`, `TENANT_ADMIN` or `PROJECT_MANAGER`), unique
  `(TenantId, Name)`; `AdminProjectCategoryController` removed (no `/api/admin` left).
- Codes per tenant (R39): `PRJ…` / `TA…` set by triggers, unique `(TenantId, Code)`.
- Task files in the tenant's folder, task notifications carry the tenant (only shown to staff
  members of that tenant), Excel export shows the tenant's ticket number.

### Backend docs

README rewritten (multi-tenancy section and route table, platform administration, tenant
settings, tickets, inbound emails, projects, structure; Singpass section removed);
`projects.md` amended by a header block (R31–R35). The backend part of the spec is complete.

### API testing (Bruno)

`ToriiBackend/bruno/`: Bruno collection of the whole API (91 requests, 8 folders), environment
`local` (`adminPassword` is a secret, set in Bruno). Running the folders in order plays one
scenario (two tenants, cross-tenant ticket, project) whose scripts chain the ids; see the README
section "Testing the API with Bruno". The files were checked with Bruno's parser
(`@usebruno/lang`). While writing it, a missing `tenant` route value was fixed in
`ProjectTaskController.Create` (`CreatedAtAction`). Phases 1–4 were then validated by the user
against a live API ("le backend est bon", 2026-12-24).

## Phase 5 — audit log, done (2026-12-24)

- `AuditLog` (+ `AuditAction`, `AuditSource`), table `AuditLogs` (no FK, `jsonb` changes, 4
  indexes), migration `AddAuditLog` with the append-only trigger.
- `IAuditContext` / `AuditContext` (scoped actor + request), filled by `AuditContextMiddleware`
  (after authentication), switched with `Use(source, actor…)` by the inbound email processor
  (`INBOUND_EMAIL`, the sender) and the seeder (`SEED`); background scopes default to `WORKER`.
- `ToriiDbContext.SaveChanges` / `SaveChangesAsync`: `AuditChangeCollector.Collect` before the
  save, entries written by a second save in the same transaction (ambient, or opened there).
  Verified offline on a change tracker: creation with values, `UPDATED` with `{ from, to }`,
  `PasswordHash` masked, soft delete → `DELETED`, join row → `LINKED`, an `UpdatedAt`-only change
  ignored.
- `AuditWriter` (own scope / DbContext, failures logged only): `SIGNED_IN`, `SIGN_IN_FAILED`,
  `SIGNED_OUT`, `TOKEN_REFRESHED`, `SESSIONS_REVOKED` (`AuthService`, `UserManager`),
  `ACCESS_DENIED` (`RequireTenantRole` / `RequireFeature`, now async filters), `FILE_DOWNLOADED`
  (ticket / task files, raw emails), `EXPORTED` (time export).
- `AuditRetentionWorker` (daily, `Audit:RetentionDays` = 365, `SET LOCAL torii.audit_purge`),
  `AUDIT_PURGED` entry.
- `AuditLogManager` + `PlatformAuditLogController`: `/api/platform/audit-logs` (filters, page),
  `/{id}` (changes as JSON), `/export` (CSV). Bruno folder `08 Audit log`, README section
  "Audit log".
- Known limits: bulk `ExecuteUpdate` / `ExecuteDelete` bypass the collector (only used for
  technical data); entries of platform entities written inside a tenant route carry that tenant.

## Database

The application is not in production (spec: "no data migration"). One incremental migration is
prepared per phase (to apply with `dotnet ef database update`, in order); they can be squashed
into a new `InitialCreate` at the end (the global code sequences and functions are all gone
after `TenantProjects`; a squash only needs `next_tenant_value()` and the three triggers).

| Phase | Migration | Status |
|---|---|---|
| 1 | `20261224133425_AddTenancy` | Prepared, **not applied** |
| 2–3 | `20261224135126_AddPartiesAndSharedTickets` | Prepared, **not applied** — **clears the business data** |
| 4 | `20261224140128_TenantProjects` | Prepared — clears projects and project categories |
| 5 | `20261224163054_AddAuditLog` | Prepared, **not applied** — table `AuditLogs` + append-only trigger `TR_AuditLogs_AppendOnly` (function `audit_logs_append_only()`) |
| fix | `20261226091418_ConvertSingpassAccounts` | Prepared, **not applied** — data only: users left with `AccountType = 'SINGPASS'` (removed enum value, reading them threw a 500 on the deleted accounts list) become `APPLICATION`; a super admin sets their password |

### Phase 1 (`AddTenancy`)

New tables `Tenants`, `TenantFeatures`, `TenantMembers`, `TenantMemberRoles`, `TenantCounters`;
`Users.Role` / `SingpassSubject` dropped, `IsSuperAdmin` added. Hand-written: `IsSuperAdmin`
filled from `Role = 'ADMIN'` before `Role` is dropped (back in `Down`); `next_tenant_value()`
created; `InboundMailboxes.TenantId → MicrosoftTenantId` is a real rename.

### Phases 2–3 (`AddPartiesAndSharedTickets`)

- **Starts with `TRUNCATE "Tickets", "TicketEdges", "Customers", "InboundMailboxes",
  "Notifications", "Projects", "StoredFiles" RESTART IDENTITY CASCADE`** (cascades to channels,
  messages, files, activities, inbound emails, customer members, project tasks…). Accounts,
  tenants and project categories are kept. Files already on disk are orphaned (keys changed).
- `Customers` renamed `Parties` (+ `Kind`, `TenantId`), `CustomerMembers` → `PartyMembers`,
  `*CustomerId` columns renamed `*PartyId` (the mailbox renames were corrected by hand:
  `TargetCustomerId → TargetPartyId`, new `TenantId`).
- `Tickets`: PK `Number` → `Id` (identity), `Reference` (unique); `TenantTickets` table; every
  `TicketNumber` FK column replaced by `TicketId`; `TicketNumbers` sequence dropped.
- Hand-written SQL: `DROP FUNCTION next_ticket_number()`; `set_tenant_ticket_number()` +
  `TR_TenantTickets_Number` (`BEFORE INSERT`, `T` + YY + counter, padding
  `greatest(6, length(n))`). `Down` drops the trigger, clears the data again and recreates
  `next_ticket_number()` before the old `Number` column comes back.

### Phase 4 (`TenantProjects`)

- Starts with `TRUNCATE "ProjectCategories", "Projects" RESTART IDENTITY CASCADE` (the global
  categories have no tenant to go to).
- `TenantId` (+ FK, index) on `ProjectCategories`, `Projects`, `ProjectTasks`, `TaskCategories`,
  `TaskFolders`, `TimeEntries`, `TaskComments`, `TaskFiles`, `TaskActivities`;
  `Projects.CustomerId` nullable; `Parties.ProjectsEnabled` dropped; unique indexes
  `(TenantId, Code)` on projects / tasks, `(TenantId, Name)` on categories,
  `(TenantId, TicketId)` on tasks; `ProjectCodes` / `TaskCodes` sequences dropped.
- Hand-written SQL: `DROP FUNCTION next_project_code()` / `next_task_code()`;
  `set_tenant_project_code()` + `TR_Projects_Code`, `set_tenant_task_code()` +
  `TR_ProjectTasks_Code` (`BEFORE INSERT`, year 0 counters). `Down` drops the triggers, clears
  the data and recreates the old functions before the column defaults come back.

## Frontend impact (API changes so far)

To apply on `ToriiFrontend` (branch `feature/archi-multi-client`):

| Change | Before | After |
|---|---|---|
| User role | `user.role` (`USER` / `ADMIN`) in `AuthResponse.user`, `/api/auth/me`, `/api/profile` | `isSuperAdmin: boolean` |
| Profile | `customers: {id, name}[]` | `parties: PartyRef[]` (`{ id, name, kind, tenantId, tenantName }`) |
| Admin users | `/api/admin/users`, `role` in bodies | `/api/platform/users`, `isSuperAdmin`; list items gain `tenantCount` |
| Account requests | `/api/admin/account-requests` | `/api/platform/account-requests` |
| Customers (admin) | `/api/admin/customers…` | `/api/t/{tenant}/settings/customers…` (+ `/settings/teams…`); members added by email |
| Ticket edges | `/api/admin/ticket-edges`, customer ids | `/api/t/{tenant}/settings/edges` (intra-tenant), `/api/platform/edges` (cross-tenant); `{ source, target: PartyRef, isCrossTenant }`, update body `{ isActive }` |
| Inbound mailboxes | `/api/admin/inbound-mailboxes`, `targetCustomerId`, `tenantId` (M365) | `/api/t/{tenant}/settings/inbound-mailboxes`, `targetPartyId` / `defaultSourcePartyId`, `microsoftTenantId`; DTO `targetParty` / `defaultSourceParty` |
| Tickets | `/api/tickets…`, numbers `TI000001` | `/api/t/{tenant}/tickets…`, numbers `T26000001` + `reference` (`TK26-XXXX-XXXX`) in list / details / notifications; `GET /by-reference/{ref}` |
| Ticket bodies | `sourceCustomerId` / `targetCustomerId` | `sourcePartyId` / `targetPartyId` (create, open channel, forward message / file) |
| Ticket DTOs | participant `{ customerId, customerName, isOwn }`, `ownCustomers`, `authorCustomerName` | participant `{ partyId, partyName, kind, tenantId, tenantName, isOwn }`, `ownParties`, `authorPartyName`; send options `{ party, targets: PartyRef[] }` |
| Internal thread | `/internal/{customerId}/messages` | `/internal/{partyId}/messages` |
| Dashboard | `/api/dashboard` | `/api/t/{tenant}/dashboard` |
| Notifications | `/api/notifications…` | `/api/t/{tenant}/notifications…` (tenant + platform) or `/api/notifications…` (platform only); DTO gains `ticketReference` |
| Ticket → task | `/api/tickets/{number}/task` | `/api/t/{tenant}/tickets/{number}/task`; eligible projects = every project of the tenant, `customerName` nullable |
| Projects | `/api/projects…` (+ `/access`), customer required | `/api/t/{tenant}/projects…` (staff only, `PROJECTS` feature; create / update / delete need `PROJECT_MANAGER`); `customer` nullable in `ProjectDto`, `customerId` optional on create **and** update; `/access` removed (use the tenant's features in `/api/me`) |
| Project categories | `/api/admin/project-categories` (ADMIN) | `/api/t/{tenant}/projects/categories` (`TENANT_ADMIN` or `PROJECT_MANAGER`) |
| Project / task codes | global `PRJ000001` / `TA000001` | same format, numbered per tenant (frontend URLs need the tenant slug) |
| Task members | members of the project's customer | active staff members of the tenant |
| Singpass | `/api/auth/singpass/*`, `/api/admin/singpass`, Singpass buttons | removed |
| Audit log | — | `/api/platform/audit-logs` (list with filters, `/{id}` with `changes`, `/export` CSV), super admins only |
| New | — | `GET /api/me` (tenants with features, roles, parties, unread), `/api/platform/tenants…` (+ `/{id}/parties`), `/api/t/{tenant}/settings[/members…]` |

## Phase 6 — frontend, done (2026-12-24)

`ToriiFrontend`, branch `feature/archi-multi-client` (one commit per step, steps listed in the
messages). Both builds (development and production) pass; nothing was run against a live API.

| Step | Commit | Content |
|---|---|---|
| 6a | `976b5ba` | `TenantService` (`/api/me`, current tenant from `/t/:tenant`, `api()` / `link()`, last tenant in localStorage), guards (tenant, home redirect, feature, staff, tenant role, super admin), routes `/t/:tenant/…` + `/platform/…`, shell menu from features / roles + tenant switcher with unread counts, "no organization" page, Singpass removed, `isSuperAdmin` |
| 6b | `7cf4c46` | Tickets on the tenant API: parties as participants, `reference` (copyable), send options, internal threads per party, notifications per tenant |
| 6c | `7ebbdb2` | Projects / tasks on the tenant API, optional and changeable customer, create / edit / delete for `PROJECT_MANAGER`, tenant links |
| 6d | `05742bb` | Tenant settings `/t/:tenant/settings/{general,members,teams,customers,edges,project-categories}`; old `/api/admin` customer / edge screens removed |
| 6e | `09f5ccb` | Platform screens `/platform/{tenants,users,account-requests,edges,audit-log}`: organizations (create with modules and first admin, edit, modules, delete with slug confirmation, open), cross-tenant edges (same screen as the tenant edges, organization then party pickers), audit log (filters period / organization / action / source / text, details with `changes`, CSV export) |
| 6f | `b9e7ffe` | Inbound mailboxes `/t/:tenant/settings/inbound-mailboxes[/:id]`: list, form (IMAP, password or Microsoft 365 OAuth2, secret kept when empty, folders, receiving party, default sender among the parties with an active edge to it, ticket defaults), details (last error, test, read now, edit, delete, emails with status filter, retry, `.eml` download) |

Remaining on the frontend:

- Pickers of organizations (platform edges, audit log filter) load the first 100 tenants only.
- Manual check of every screen against the API once the migrations are applied.

## Next step

1. Backend docs: **done**. Phase 5 audit log: **done** (see above); apply `AddAuditLog`.
2. Phase 6 — frontend: **done** (see above).
3. Apply the four migrations (`AddTenancy`, `AddPartiesAndSharedTickets`, `TenantProjects`,
   `AddAuditLog`) and test the whole flow manually (Bruno collection + frontend).
