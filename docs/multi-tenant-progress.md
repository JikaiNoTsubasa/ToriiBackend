# Multi-tenancy — implementation progress

Working log of the implementation of [`multi-tenant.md`](multi-tenant.md) (the spec: rules
R1–R42 are referenced below). Branch `feature/archi-multi-client` in both repositories.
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
| 1. Platform layer (tenants, features, members + roles, super admin, tenant context, query filters, write guard, counters, `/api/me`, platform tenants API, Singpass removal) | **Done** | Not started |
| 2. Parties (`Team` / `Customer`, tenant settings for teams and customers) | **Done** | Not started |
| 3. Tickets (parties as participants, edges, `TenantTicket` + reference, visibility, `/t/{tenant}` routes, notifications, files per tenant, inbound mailboxes) | **Done** (see gaps) | Not started |
| 4. Projects (tenant ownership, optional customer, `PROJECT_MANAGER`, categories, codes per tenant) | Not started — **projects are broken until then** (see gaps) | Not started |
| 5. Frontend (tenant routes and switcher, settings and platform screens, modules) | — | Not started |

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

### Gaps left for phase 4 (do not forget)

- **Projects are not tenant-scoped yet**: `/api/projects/…` has no tenant context, so everything
  touching tickets from a project (create a task from a ticket, task → ticket link) fails, and
  project visibility still goes through `Customer.ProjectsEnabled` + customer members.
- `TaskManager.Files` stores task files in the `platform` folder (`SaveAsync(null, …)`); the
  Excel export shows the ticket **reference** instead of a tenant number.
- Task notifications (`TASK_ASSIGNED` / `TASK_COMMENTED`) have no `TenantId` yet: they show in
  every tenant's bell. Give them the project's tenant.
- `AdminProjectCategoryController` (`/api/admin/project-categories`, `SUPER_ADMIN`) → tenant
  categories (R35).
- README not updated yet (Authentication, Tickets, Inbound emails, Administration, Singpass,
  Structure): do it at the end of the backend work, with the `projects.md` amendments (R31–R35).

## Database

The application is not in production (spec: "no data migration"). One incremental migration is
prepared per phase (to apply with `dotnet ef database update`, in order); they can be squashed
into a new `InitialCreate` at the end. **Until phase 4 the global functions
`next_project_code()` / `next_task_code()` are still used**: a squashed migration must keep them
until then.

| Phase | Migration | Status |
|---|---|---|
| 1 | `20261224133425_AddTenancy` | Prepared, **not applied** |
| 2–3 | `20261224135126_AddPartiesAndSharedTickets` | Prepared, **not applied** — **clears the business data** |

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
| Ticket → task | `/api/tickets/{number}/task` | `/api/t/{tenant}/tickets/{number}/task` |
| Singpass | `/api/auth/singpass/*`, `/api/admin/singpass`, Singpass buttons | removed |
| New | — | `GET /api/me` (tenants with features, roles, parties, unread), `/api/platform/tenants…` (+ `/{id}/parties`), `/api/t/{tenant}/settings[/members…]` |

## Next step

Phase 4 — projects (spec R31–R35, `projects.md` amendments):

1. `Project`, `ProjectTask`, `TaskCategory`, `TaskFolder`, `TimeEntry`, `TaskComment`, `TaskFile`,
   `TaskActivity`, `ProjectCategory` become tenant-owned (`TenantEntity` / `ITenantOwned`,
   denormalized `TenantId`); `Project.CustomerId` nullable (customer of the same tenant, 400
   otherwise); drop `Customer.ProjectsEnabled`.
2. Routes under `/api/t/{tenant}/projects…` with `[RequireFeature(PROJECTS)]` + `[RequireStaff]`;
   visibility = staff members of the tenant (R31); create / update / delete require
   `PROJECT_MANAGER` (R32); responsibles = active staff members (R33); task from a ticket visible
   in the tenant (R34).
3. Categories per tenant (`/api/t/{tenant}/projects/categories`, `TENANT_ADMIN` or
   `PROJECT_MANAGER`, unique per tenant, R35); remove `AdminProjectCategoryController`.
4. Per-tenant codes: triggers on `Projects` / `ProjectTasks` (`PRJ` / `TA` + `next_tenant_value`,
   year 0), unique `(TenantId, Code)`, drop `next_project_code()` / `next_task_code()` and their
   sequences.
5. Task files in the tenant folder, task notifications with the project's tenant, export with
   the tenant ticket number.
6. Migration `TenantProjects` (projects were already cleared by the phase 2–3 migration).
