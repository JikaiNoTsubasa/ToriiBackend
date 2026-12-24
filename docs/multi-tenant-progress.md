# Multi-tenancy — implementation progress

Working log of the implementation of [`multi-tenant.md`](multi-tenant.md) (the spec: rules
R1–R42 are referenced below). Branch `feature/archi-multi-client` in both repositories.
Update this file at the end of every work session: it is the entry point to resume.

**Conventions kept during the work**

- One EF migration per phase is **prepared** (generated + reviewed, special SQL added by hand)
  but **never applied** by the developer agent: `dotnet ef database update` is run by the user.
  See [Database](#database).
- No test is written or run by the developer agent. Every step ends with a green `dotnet build`.
- Commits list the steps of the phase they contain.

## Status

| Phase (spec "Implementation order") | Backend | Frontend |
|---|---|---|
| 1. Platform layer (tenants, features, members + roles, super admin, tenant context, query filters, write guard, counters, `/api/me`, platform tenants API, Singpass removal) | **Done** (see gaps below) | Not started |
| 2. Parties (`Team` / `Customer`, tenant settings for teams and customers) | Not started | Not started |
| 3. Tickets (parties as participants, edges, `TenantTicket` + reference, visibility, `/t/{tenant}` routes, notifications, files per tenant, inbound mailboxes) | Not started | Not started |
| 4. Projects (tenant ownership, optional customer, `PROJECT_MANAGER`, categories, codes per tenant) | Not started | Not started |
| 5. Frontend (tenant routes and switcher, settings and platform screens, modules) | — | Not started |

## Phase 1 — done (2026-12-24)

### What exists now

- **Models**: `Tenant`, `TenantFeature` + `Feature` enum (`TICKETS`, `PROJECTS`), `TenantMember`
  + `TenantMemberRole` + `TenantRole` enum (`TENANT_ADMIN`, `PROJECT_MANAGER`) and
  `TenantRoles.RequiredFeature` / `IsAvailable` (R11), `TenantCounter` + `TenantCounters` names
  (R39), `ITenantOwned` / `TenantEntity` (base of tenant-owned rows), `PlatformRoles.SuperAdmin`.
- **`User.IsSuperAdmin`** replaces `UserRole` (deleted). JWT: role claim `SUPER_ADMIN` only for
  super admins (`TokenService`); tenant roles are never in the token (R12).
- **Tenant context** (`Services/Tenancy/`):
  - `ITenantContext` / `TenantContext` (scoped): tenant id, slug, name, user, `IsSuperAdmin`,
    `IsStaff`, effective `Roles` (super admins get every role whose feature is on, R18),
    `Features`, `Bypass()` scope for platform managers.
  - `TenantContextResolver`: resolves a slug (R17, 404 when unreachable; super admins reach
    disabled tenants), `EnterAsync(tenantId, userId)` for background work (to be used by the
    inbound email worker in phase 3).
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
  Only `TenantMember` is tenant-owned so far: the next phases mark their entities.
- **Platform API** (`SUPER_ADMIN`):
  - `/api/platform/tenants` — `TenantManager` + `PlatformTenantController`: paged list
    (`search`, `page`, `pageSize`), get, create (features default `TICKETS`, optional first
    tenant admin by email, one transaction), update (name, isActive), `PUT /{id}/features`,
    soft delete (slug stays reserved).
  - `/api/platform/users` — the former `/api/admin/users` (`PlatformUserController`,
    `UserManager`): `role` → `isSuperAdmin`, DTO gains `tenantCount`; safeguards moved to super
    admins (R10).
  - `/api/platform/account-requests` — the former `/api/admin/account-requests`; notifications
    go to super admins (R15).
- **Tenant API**: `/api/t/{tenant}/settings` (`TenantSettingsController`,
  `TenantMemberManager`, `[RequireStaff]` + `TENANT_ADMIN`): `GET`/`PUT` (name), members list /
  get / add by email (R13, `UserManager.FindOrCreateAsync`) / update (`isActive`, roles) /
  remove (soft delete), with the R14 safeguards and the "role needs its feature" rule (400).
- **`GET /api/me`** (`MeController`, `TenantManager.GetMeAsync`): user, `isSuperAdmin`,
  reachable tenants with features, `isStaff`, effective roles (R20).
- **Singpass removed** (R42): models, managers, services, controllers, DTOs, exception,
  `AccountType.SINGPASS`, `User.SingpassSubject`, `jose-jwt` package, memory cache registration.
- `InboundMailbox.TenantId` (Microsoft 365 directory id) renamed **`MicrosoftTenantId`** (DTO
  field `microsoftTenantId`) to free the name for the tenant column.

### Gaps left for later phases (do not forget)

- R3 default team at tenant creation → phase 2 (needs `Team`).
- `MeTenantDto` has no `parties` yet (R20) → phase 2; `unreadNotifications` is always `0` until
  notifications get a `TenantId` → phase 3.
- `TenantContextResolver` only knows staff members: **portal users** (customer members, R17 /
  R19) must be added in phase 2, with `PartyIds` on the context.
- The other `/api/admin/*` controllers (customers, ticket edges, inbound mailboxes, project
  categories) still work globally, now restricted to `SUPER_ADMIN`; they move to
  `/api/t/{tenant}/settings/…` in phases 2–4.
- `UserDto` / `ProfileDto` still list global customers (`ProfileDto.Customers`) → phase 2.
- README not updated yet (sections Authentication, Administration, Singpass, Structure): do it
  at the end of the backend work, with the `projects.md` amendments (R31–R35).

## Database

The application is not in production (spec: "no data migration"). One incremental migration is
prepared per phase (to apply with `dotnet ef database update`, in order); they can be squashed
into a new `InitialCreate` at the end. **Until phase 3–4 the global code functions
`next_ticket_number()`, `next_project_code()`, `next_task_code()` are still used**: a squashed
migration must keep them until then.

| Phase | Migration | Status |
|---|---|---|
| 1 | `20261224133425_AddTenancy` | Prepared, **not applied** |

### Phase 1 schema changes (`AddTenancy`)

Hand-written parts of the migration: `IsSuperAdmin` is added and filled from `Role = 'ADMIN'`
before `Role` is dropped (and back in `Down`); `next_tenant_value()` is created (dropped in
`Down`). The column rename `InboundMailboxes.TenantId → MicrosoftTenantId` is a real rename.

- New tables: `Tenants` (unique `Slug`, unique `Name` filtered on `IsDeleted = false`),
  `TenantFeatures` (PK `TenantId, Feature`), `TenantMembers` (unique `TenantId, UserId` filtered
  on `IsDeleted = false`, index `UserId`), `TenantMemberRoles` (PK `TenantMemberId, Role`),
  `TenantCounters` (PK `TenantId, Name, Year`).
- `Users`: drop `Role` and `SingpassSubject` (+ its unique index), add `IsSuperAdmin boolean
  NOT NULL DEFAULT false`. With existing data: `UPDATE "Users" SET "IsSuperAdmin" = true WHERE
  "Role" = 'ADMIN'` before dropping `Role`.
- Drop table `SingpassConfigs`.
- `InboundMailboxes`: rename column `TenantId` → `MicrosoftTenantId`.
- SQL to add by hand in the migration (used from phase 3 on, harmless before):

```sql
-- Up
CREATE FUNCTION next_tenant_value(tenant_id bigint, counter text, year int) RETURNS bigint
LANGUAGE sql AS $$
    INSERT INTO "TenantCounters" ("TenantId", "Name", "Year", "LastValue")
    VALUES (tenant_id, counter, year, 1)
    ON CONFLICT ("TenantId", "Name", "Year")
    DO UPDATE SET "LastValue" = "TenantCounters"."LastValue" + 1
    RETURNING "LastValue";
$$;

-- Down
DROP FUNCTION next_tenant_value(bigint, text, int);
```

The per-table `BEFORE INSERT` triggers (spec "Per-tenant numbering") come with phases 3 and 4.

## Frontend impact (API changes so far)

To apply on `ToriiFrontend` (branch `feature/archi-multi-client`):

| Change | Before | After |
|---|---|---|
| User role | `user.role` (`USER` / `ADMIN`) in `AuthResponse.user`, `/api/auth/me`, `/api/profile` | `isSuperAdmin: boolean` |
| Admin users | `/api/admin/users`, `role` in bodies | `/api/platform/users`, `isSuperAdmin`; list items gain `tenantCount` |
| Account requests | `/api/admin/account-requests` | `/api/platform/account-requests` |
| Other admin screens | `/api/admin/{customers,ticket-edges,inbound-mailboxes,project-categories}` for ADMIN | same routes, `SUPER_ADMIN` only (temporary) |
| Singpass | `/api/auth/singpass/*`, `/api/admin/singpass`, Singpass buttons | removed |
| Inbound mailbox | `tenantId` (Microsoft 365) | `microsoftTenantId` |
| New | — | `GET /api/me`, `/api/platform/tenants…`, `/api/t/{tenant}/settings[/members…]` |

## Next step

Phase 2 — parties. Plan:

1. `Party` (abstract, `TenantEntity`, TPH on `Kind` = `PartyKind` `TEAM` / `CUSTOMER`) with
   `Team : Party` and `Customer : Party` (drop `Customer.ProjectsEnabled`), `PartyMembers`
   (N-N `User`, index `UserId`); unique `(TenantId, Kind, Name)` filtered on live rows.
2. Replace `Customer` references by `Party` where a participant is meant: `ChannelParticipant`
   (`PartyId`), `TicketEdge` (`SourcePartyId` / `TargetPartyId`), `InboundMailbox`
   (`TargetPartyId` / `DefaultSourcePartyId`) — this is where phases 2 and 3 meet: do them
   together or keep tickets compiling against `Party` first.
3. Tenant settings: `/teams`, `/customers` (+ members, R13 for customer members, R21–R24);
   default team on tenant creation (R3); removing a staff member removes them from the teams
   (R22).
4. `TenantContextResolver`: portal users (customer members) reach the tenant; `PartyIds` on
   the context; `MeTenantDto.parties`.
