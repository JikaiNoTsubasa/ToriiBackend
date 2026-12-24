| POST   | `…/{number}/channels/{channelId}/files/{fileId}/forward` | Forward `{ targetChannelId }` or `{ sourcePartyId, targetPartyId }`| GET    | `…/{number}/channels/{channelId}/files/{fileId}` || POST   | `…/{number}/channels/{channelId}/files` |# ⛩️ ToriiBackend

API of Torii, a web-based project management tool. "Torii" as in the Japanese
gates: the entrance to your projects.

The Angular frontend lives in the separate **ToriiFrontend** repository.

## Stack

- **.NET 10** (ASP.NET Core Web API) — `Torii.Api`
- **EF Core** + **PostgreSQL** (Npgsql)
- **Auth**: JWT access token + refresh token (rotated on every use), BCrypt passwords
- **Errors**: normalized ProblemDetails responses (RFC 9457)
- **Logging**: Serilog — colored console + rolling files (`Torii.Api/logs/`)

## Logging

Set up in `Torii.Api/Logging/LoggingExtensions.cs` (sinks and templates are in code, so the
API logs even without configuration):

- **Console**: `[HH:mm:ss LVL] Source: message`;
- **Files**: `logs/torii-YYYYMMDD.log` under the content root, with full date and offset;
  a new file every day or at 10 MB, the last 14 are kept (ignored by git);
- **Requests**: one line per HTTP request (method, path, status, duration);
  4xx → warning, 5xx → error;
- **EF Core** is silenced (no SQL); database errors are still logged by `GlobalExceptionHandler`.

Levels are tuned in the `Serilog:MinimumLevel` section of `appsettings*.json`
(`Torii` is at `Debug` in Development).

## Prerequisites

- **.NET SDK 10** (`dotnet --version` → `10.0.x`)
- **PostgreSQL** (local or remote)
- EF Core tool: pinned locally in `dotnet-tools.json` → `dotnet tool restore`

## Configuration

Copy `Torii.Api/appsettings.example.json` to `Torii.Api/appsettings.json`
(ignored by git) and fill in:

- `ConnectionStrings:ToriiDb` — PostgreSQL connection string;
- `Jwt:Key` — secret key of **≥ 32 characters** (HMAC-SHA256).

> In dev, an empty key lets the API start but tokens will not be reliable.
> To keep secrets out of the repository, prefer `dotnet user-secrets` or an
> environment variable.

## Database

Migrations live in `Torii.Api/Migrations` (`InitialCreate`, `AddUserRole`,
`AddedAccountType`, `AddTicket`, `AddedCustomers`, `AddTicketChannels`, `AddedTicketTitle`,
`AddTicketEdges`, `AddTicketMessages`, `ReleaseDeletedUserEmails`, `AddTicketCreator`,
`AddChannelStatus`, `AddMessageForward`, `AddChannelFilesAndActivities`, `AddUserAvatar`,
`AddTicketTypeAndPriority`, `AddAccountApproval`, `AddSingpass`, `AddInternalThreads`,
`AddProjects`, `AddCustomerProjectsEnabled`, `AddProjectTasks`, then the multi-tenancy ones
`AddTenancy`, `AddPartiesAndSharedTickets`, `TenantProjects` — the last two **clear the
business data**, see [`docs/multi-tenant-progress.md`](docs/multi-tenant-progress.md)):

```bash
cd Torii.Api
dotnet ef database update
```

To evolve the schema: `dotnet ef migrations add <Name>` then
`dotnet ef database update`.

## First super admin account (seed)

At startup, `Data/Seeders/AdminSeeder.cs` creates a **super admin** account **as long as
no super admin exists** (idempotent), from the `Seed:Admin` section. No tenant is seeded: the
super admin creates them through the platform API.

```bash
cd Torii.Api
dotnet user-secrets init
dotnet user-secrets set "Seed:Admin:Email" "admin@torii.dev"
dotnet user-secrets set "Seed:Admin:Password" "a-strong-password"
dotnet user-secrets set "Seed:Admin:DisplayName" "Administrator"   # optional
```

(or the `Seed__Admin__Email` / `Seed__Admin__Password` environment variables).
Without configuration, a warning is logged and nothing is created. If the email
already exists without the super admin role, the account is not promoted (warning). The
role is carried in the JWT: `[Authorize(Roles = PlatformRoles.SuperAdmin)]` (`SUPER_ADMIN`).

## Running in development

```bash
cd Torii.Api
dotnet run --launch-profile http   # http://localhost:5080
```

- OpenAPI (dev): `http://localhost:5080/openapi/v1.json`
- CORS allowed for the frontend on `http://localhost:4200` (`Program.cs`).
- VS Code: **Run and Debug → "API (.NET debug)"**, EF tasks in `.vscode/tasks.json`.
- Sample requests: `Torii.Api/Torii.Api.http` (authentication only) and the Bruno collection below.

### Testing the API with Bruno

[`bruno/`](bruno) is a [Bruno](https://www.usebruno.com/) collection covering the API (91
requests). Open the folder in Bruno, pick the **local** environment (`baseUrl`, `adminEmail`,
`tenantA` / `tenantB` slugs) and set the secret `adminPassword` (the `Seed:Admin` password; Bruno
keeps secrets out of the files). Requests inherit the bearer token from the collection.

Run **01 Auth / Login** first, then the folders in order: they form one scenario whose scripts
store the ids they create (`bru.setVar`):

1. **Platform**: creates the tenants `s2i` (TICKETS + PROJECTS) and `sportz` (TICKETS) with the
   super admin as first tenant admin (member of their default team), and links their default
   teams with cross-tenant edges;
2. **Tenant settings** (of `{{tenant}}`): member, team, customer with a portal user, intra-tenant
   edges, a disabled sample mailbox;
3. **Tickets**: a ticket created in `sportz` for `s2i`, found in `s2i` by its reference (each
   tenant has its own number), replies, status, internal thread, a new channel to the customer,
   a forward;
4. **Dashboard and notifications**, then **Projects**: category, project linked to the customer,
   tasks (one from the ticket), time, comments, folders, Excel export.

Re-running the tenant creation answers 409 once the tenants exist: **List tenants** recovers their
ids. File uploads are not in the collection (they need a local file).

## Multi-tenancy

Full specification: [`docs/multi-tenant.md`](docs/multi-tenant.md) (rules R1–R42), progress
log: [`docs/multi-tenant-progress.md`](docs/multi-tenant-progress.md).

- **Tenants** (`Tenant`): legal entities sharing the deployment, identified in URLs by an
  immutable slug. Each one enables **features** (`TICKETS`, `PROJECTS`); a module's endpoints
  carry `[RequireFeature(Feature.X)]` (403 `FEATURE_DISABLED`).
- **Accounts** are global (one per email). Platform role: `User.IsSuperAdmin` (JWT role
  `SUPER_ADMIN`), sees and manages every tenant. Roles inside a tenant (`TenantMember` +
  `TenantRole`: `TENANT_ADMIN`, `PROJECT_MANAGER`) are loaded per request, never in the token.
- **Parties** take part in ticket channels: a tenant's **teams** (staff members) and
  **customers** (portal users). A portal user only reaches the tenant's tickets.
- **Tenant context**: routes under `/api/t/{tenant}/…` are resolved by `TenantContextFilter`
  into `ITenantContext` (404 when the user cannot reach the tenant). `ToriiDbContext` filters
  every `ITenantOwned` entity on it (no tenant = no row) and guards writes. `Party` and
  `TenantTicket` are not filtered (they cross tenants): their managers filter explicitly.
- **Numbering** per tenant (PostgreSQL triggers + `next_tenant_value()`): tickets `T26000001`
  (restarting every year), projects `PRJ000001`, tasks `TA000001`; tickets also have a global
  reference `TK26-XXXX-XXXX` shared by every tenant involved.

| Prefix | Scope | Access |
|---|---|---|
| `/api/auth`, `/api/profile`, `/api/me`, `/api/users/{id}/avatar`, `/api/notifications` | Global | Bearer (auth: anonymous) |
| `/api/platform/…` | Tenants, users, account requests, cross-tenant edges | `SUPER_ADMIN` |
| `/api/t/{tenant}/…` | Tickets, dashboard, notifications, projects | staff / portal users of the tenant |
| `/api/t/{tenant}/settings/…` | Tenant administration | `TENANT_ADMIN` (and super admins) |

`GET /api/me` returns the user, `isSuperAdmin` and the reachable tenants with their features,
the user's effective roles and parties, and the unread notification count.

## Authentication

Endpoints (`Controllers/AuthController.cs`, `/api/auth` prefix):

| Method | Route       | Description                              | Auth       |
|--------|-------------|------------------------------------------|------------|
| POST   | `/register` | Requests an account (202, no tokens)     | no         |
| POST   | `/login`    | Signs in, returns the tokens             | no         |
| POST   | `/refresh`  | Exchanges a refresh token for new tokens | no         |
| POST   | `/logout`   | Revokes a refresh token                  | no         |
| GET    | `/me`       | Current user                             | **Bearer** |

```bash
curl -X POST http://localhost:5080/api/auth/register \
  -H "Content-Type: application/json" \
  -d '{"email":"a@b.co","password":"password123","displayName":"Alice","position":"PM"}'
```

### Account requests (sign-up with approval)

`/register` creates a `PENDING`, disabled account (`User.Status`, `AccountStatus` enum) and
sends an `ACCOUNT_REQUESTED` in-app notification (a platform one) to every active super admin. No session
is issued. Signing in with valid credentials of a pending or declined account answers
**403** with a `code` extension (`ACCOUNT_PENDING` / `ACCOUNT_REJECTED`); the status is only
revealed once the password is verified.

Super admins review the requests (`Controllers/Platform/PlatformAccountRequestController.cs`,
`/api/platform/account-requests` prefix, **SUPER_ADMIN**); an approved account belongs to no
tenant until a tenant admin adds it:

| Method | Route           | Description |
|--------|-----------------|-------------|
| GET    | `/`             | Pending requests, oldest first |
| GET    | `/count`        | Number of pending requests (menu badge) |
| POST   | `/{id}/approve` | Activates the account (`ACTIVE`) |
| POST   | `/{id}/reject`  | Marks it `REJECTED` (stays disabled, keeps its email) |

Either decision removes the request's notifications; deciding a request that is no longer
pending answers 404. Pending accounts are not listed in `/api/platform/users`; declined ones
are (`status: REJECTED`), and enabling one there approves it. Deleting it frees the email.

## Profile

Endpoints of the signed-in user (`Controllers/ProfileController.cs`, `/api/profile` prefix, **Bearer**):

| Method | Route                   | Description |
|--------|-------------------------|-------------|
| GET    | `/`                     | Own profile (identity, `isSuperAdmin`, parties in every tenant, avatar) |
| PUT    | `/`                     | Update `{ displayName }` |
| PUT    | `/email`                | Change `{ newEmail, currentPassword }` (400 wrong password, 409 taken) |
| PUT    | `/password`             | Change `{ currentPassword, newPassword }`: every session is revoked, a fresh `AuthResponse` is returned |
| POST   | `/avatar`               | Upload an avatar (multipart `file`; PNG, JPEG, WebP or GIF checked from the file signature, 5 MB max) |
| DELETE | `/avatar`               | Back to the default avatar |
| POST   | `/sessions/revoke-all`  | Sign out of all devices |

A wrong current password answers **400** (not 401, which the client treats as an expired
session). Uploaded avatars are stored with the file storage and served **anonymously** by
`GET /api/users/{id}/avatar` (an `<img>` cannot send the Bearer token); `User.AvatarUrl`
becomes `/api/users/{id}/avatar?v={version}`, the version changing on every upload so the
response can be cached for 30 days.

## Tickets

All ticket routes live under `/api/t/{tenant}/tickets` (`[RequireFeature(TICKETS)]`); below,
`…` stands for that prefix.

- A ticket is **shared** by every tenant involved in it (a tenant is involved as soon as one of
  its parties takes part in a channel). Internal `Id`, never exposed; each tenant gives it its
  own **number** (`TenantTicket`, `T26000001`, trigger `TR_TenantTickets_Number`) used in its
  routes, and every ticket has a global **reference** `TK26-XXXX-XXXX` (`TicketReferences`),
  common to all tenants to talk about it outside the app.
- Model: `Ticket` 1─N `TicketChannel` (bidirectional) 1─N `ChannelParticipant` N─1 `Party`
  (team or customer, of any tenant) N─N `User` (`PartyMembers` table); `TicketChannel` 1─N
  `TicketMessage` (author = `User`).
- Visibility (`TicketManager.QueryVisible`): a ticket is visible in a tenant when one of the
  user's parties of that tenant (`ITenantContext.PartyIds`) takes part in one of its channels
  (soft-deleted channels excluded, no admin exception). Reuse it for every ticket endpoint.
- Internal threads: each party taking part in a ticket can have a private thread on it
  (`TicketChannel.IsInternal`, one participant: that party), seen and notified to its members
  only. `POST …/{number}/internal/{partyId}/messages` posts in it and creates it with its first
  message; the regular channel endpoints (reply, files, forward) then work on it. It has no
  status, does not grant access to the ticket, and is left out of the ticket list and the
  dashboard. Forwarding a message out of it to an exchange is allowed (an explicit action, the
  UI warns).

- Creation (`TicketManager.CreateAsync`): the user picks one of their parties as the source, a
  target allowed by an active ticket edge (possibly a party of another tenant), a title and a
  content. In one transaction it creates the ticket, its reference, the number of every tenant
  involved, its channel (source + target as participants) and the first `TicketMessage`. 403 if
  the user is not a member of the source party or no edge allows source → target; 400 on an
  empty title / content. Opening a channel or forwarding into a new one brings the target's
  tenant in (it gets its number).

| Method | Route | Description |
|--------|-------|-------------|
| GET    | `…?search=&status=&type=&priority=&sort=&dir=&page=&pageSize=` | One page of the visible tickets, newest first by default (see below) |
| GET    | `…/send-options` | User's parties that may send, with their targets |
| POST   | `…` | Create `{ sourcePartyId, targetPartyId, title, content, type, priority }` |
| GET    | `…/by-reference/{reference}` | `{ number }` of the ticket in this tenant (404 when not visible here) |
| PUT    | `…/{number}/channels/{channelId}/status` | Change a channel's status `{ status }` (404 if not a participant) |
| GET    | `…/{number}` | Details: the user's channels with their messages (404 if none) |
| POST   | `…/{number}/channels/{channelId}/messages` | Reply in a channel `{ content }` (participants only) |
| POST   | `…/{number}/channels/{channelId}/messages/{messageId}/forward` | Forward a message `{ targetChannelId }` or `{ sourcePartyId, targetPartyId }` (+ optional `comment`) |
| POST   | `…/{number}/channels` | Open a channel `{ sourcePartyId, targetPartyId, content }` (edge required; 409 if these parties are already linked) |

Each ticket has a **type** (`BUG`, `INCIDENT`, `FEATURE_REQUEST`, `IMPROVEMENT`, `REQUEST`,
`QUESTION`; default `REQUEST`) and a **priority** (`CRITICAL`, `HIGH`, `MEDIUM`, `LOW`; default
`MEDIUM`), shared by all its channels and tenants: chosen on creation, changed by any
participant with `PUT …/{number}/classification` `{ type, priority }`.

The list is filtered and paginated server-side and returns a `PagedResult`
(`{ items, page, pageSize, totalCount, totalPages }`): `search` matches the tenant number, the
title or the reference (case-insensitive `ILIKE`, wildcards escaped); `status` (repeatable,
`?status=NEW&status=IN_PROGRESS`) keeps tickets where at least one of the user's channels has
one of them; `type` / `priority` (repeatable too) keep tickets of one of them — an absent
filter means "any"; `page` is 1-based, `pageSize` defaults to 25 (max 100).
`sort` = `CREATED_AT` (default) | `NUMBER` | `TITLE` | `TYPE` | `PRIORITY` (by urgency, not
alphabetically) | `CREATED_BY` (creator's name), `dir` = `DESC` (default) | `ASC`; ties are broken
newest first so that paging stays stable.

The list and the details only return the channels the user takes part in: the same ticket
looks different depending on who reads it (e.g. a channel opened between Globex and a
subcontractor is invisible to the original requester). Participants carry their party kind and
tenant, so parties of other tenants can be flagged. Each message tells its author's party in
the channel, `isMine` and `isOwnSide` (written by the user's side).

### Activity feed & files

Each channel has an activity feed (`TicketActivities`): `CHANNEL_OPENED`, `STATUS_CHANGED`
(from → to), `FILE_UPLOADED`, `FILE_FORWARDED`, `TYPE_CHANGED` / `PRIORITY_CHANGED` (from → to;
ticket-wide, so logged in every channel of the ticket) — with the actor and the date. The details
return it next to the messages; the UI merges both into one chronological feed. The
`AddChannelFilesAndActivities` migration backfills the opening of existing channels and their
last known status change.

Files are stored **on disk** under `Storage:Path` (default `storage/files`, relative to the
content root; git-ignored), one folder per tenant: `{tenantId}/yyyy/MM/{guid}` keys generated by
the app (`platform/…` for avatars); the metadata lives in
`StoredFiles`. A file is attached to channels through `ChannelFiles` links: forwarding a file
only adds a link with the same file id (the content is never copied). Downloads go through a
channel the user sees, and are always served as attachments with `nosniff`.
`Storage:MaxFileSizeMb` (default 25) limits each file; one upload request is limited to 100 MB.

| Method | Route | Description |
|--------|-------|-------------|
| POST   | `…/{number}/channels/{channelId}/files` | Upload (multipart field `files`, several allowed) |
| GET    | `…/{number}/channels/{channelId}/files/{fileId}` | Download |
| POST   | `…/{number}/channels/{channelId}/files/{fileId}/forward` | Forward `{ targetChannelId }` or `{ sourcePartyId, targetPartyId }` (409 if already there) |

Forwarding (`TicketManager.ForwardMessageAsync`) copies a message the user sees into another
channel of the same ticket: an existing channel of the user, or the channel between one of
their parties and a target party — reused when it exists (no edge needed, like a reply),
created otherwise (active edge required). The forward is a new message by the user whose
`Content` is the optional comment and `ForwardedFromId` links the root original (forwarding
a forward without comment points to the original, never a chain). Its DTO carries the
original in `forwarded` (author, author's party, date, content).

### Statuses (per channel)

Each `TicketChannel` has its own `Status` (`TicketStatus` enum, `NEW` on creation), plus
`StatusChangedAt` / `StatusChangedById`. Any member of a party of the channel can change
it; transitions are free (a closed channel can be reopened).

| Status                    | Meaning                                               |
|---------------------------|-------------------------------------------------------|
| `NEW`                     | Created, not yet looked at                            |
| `ACKNOWLEDGED`            | Seen and accepted, work not started yet               |
| `IN_PROGRESS`             | Being worked on                                       |
| `WAITING_FOR_REQUESTER`   | Waiting for an answer from the requester              |
| `WAITING_FOR_THIRD_PARTY` | Waiting for an external party (supplier, other team…) |
| `ON_HOLD`                 | Deliberately paused                                   |
| `RESOLVED`                | A solution was provided, waiting for confirmation     |
| `CLOSED`                  | Done                                                  |
| `CANCELLED`               | Dropped without resolution                            |

Message content is HTML from the rich text editor: Angular sanitizes it when rendered
with `[innerHTML]`, but sanitize it on the backend before any use outside the app
(emails, exports).

## Dashboard

`GET /api/t/{tenant}/dashboard` (`TicketManager.GetDashboardAsync`) computes the home dashboard
of a tenant over the channels the user can see there: KPIs (open conversations, conversations awaiting the user's side —
latest message from the other side —, tickets created in 7 days, channels resolved / closed in
30 days, messages in 14 days), channels by status, open tickets by priority, messages per UTC
day (14 days, zeros included), the conversations waiting for an answer (most urgent, then
longest waiting first) and the latest tickets.

## Notifications

In-app notifications (`Notifications` table, `NotificationManager`). A message posted or
forwarded into a channel notifies every active member of the channel's parties except its
author, once per tenant of their party (`Notification.TenantId`); task notifications belong to
the project's tenant, account requests to the platform (no tenant). Unread notifications are **coalesced per channel** (`Count`, latest actor / message /
date) instead of piling up; replying in a channel marks the author's own notification of it
read. A notification is only listed while its channel is still visible to the recipient.
Routes exist under `/api/t/{tenant}/notifications` (that tenant's notifications + the platform
ones; the DTO gives the tenant's ticket number and the reference) and `/api/notifications`
(platform ones only):

| Method | Route | Description |
|---|---|---|
| GET | `/api/notifications?unreadOnly=&take=` | Latest notifications (newest first, 20 by default, 50 max) + unread total |
| GET | `/api/notifications/unread` | `{ count, latestAt }` — cheap, polled by the UI |
| POST | `/api/notifications/{id}/read` | Marks one read |
| POST | `/api/notifications/channels/{channelId}/read` | Marks a channel's notifications read (sent when it is viewed) |
| POST | `/api/notifications/read-all` | Marks everything read |

## Inbound emails (tickets by email)

Tenant admins declare IMAP mailboxes (`InboundMailbox`, tenant-owned); `InboundEmailWorker`
(hosted service, 1-minute tick) reads the **unread** emails of each enabled mailbox once its poll
interval has elapsed, in the mailbox's tenant (`Services/InboundMail/`):

1. Each email is stored first: raw `.eml` in the file storage + an `InboundEmail` row, unique per
   mailbox and Message-ID (an email is never processed twice).
2. `InboundEmailProcessor` rejects automatic messages (`Auto-Submitted`, `Precedence: bulk`,
   mailing lists, bounces, robot addresses, the mailbox itself) and — when
   `RequireSenderAuthentication` is on (default) — senders not authenticated by the receiving
   server (topmost `Authentication-Results`: DMARC pass, or DKIM / SPF pass aligned with the From
   domain), since a From address is trivial to forge.
3. The sender must be an **active Torii user** (`Users.Email`) who can reach the mailbox's tenant;
   the processing then acts as them in that tenant (`TenantContextResolver.ActAsAsync`).
4. **Reply**: a subject tagged with the tenant's number (`[T26000123]`) or the global reference
   (`[TK26-7K4P-9QXM]`), or an `In-Reply-To` / `References` pointing to an email of the tenant
   already turned into a ticket, adds a message (quoted text stripped) to the sender's channel of
   that ticket (the one with the mailbox's target party first).
5. Otherwise a **new ticket** is created on the sender's behalf, to the mailbox's target party (a
   team or customer of the tenant), from the sender's party allowed by an active edge (the
   mailbox's default source party when there are several; rejected when ambiguous), with the
   mailbox's default type / priority. The
   title is the subject (without `Re:` / `Fwd:`), the content the sanitized HTML (`HtmlSanitizer`:
   no styles, classes, ids nor images) or the text part.
6. Attachments are uploaded to the channel (attached emails as `.eml`); files over
   `Storage:MaxFileSizeMb` are skipped and noted in the email's details.
7. The email is marked read, and moved to the processed folder when one is set. A crash leaves it
   unread (status `FAILED`) and the next polls retry it, 3 attempts in all.

Everything goes through `TicketManager` as the sender, so edges, visibility and notifications
behave as in the UI. Emails over 50 MB are rejected without being downloaded; 50 emails at most
are read per poll.

**Authentication**: `PASSWORD` (username + password / app password) or `MICROSOFT_OAUTH2`
(Microsoft 365, which no longer accepts passwords: client credentials with an app registration
holding the `IMAP.AccessAsApp` permission + an Exchange service principal granted on the mailbox;
the secret is the client secret). Secrets are encrypted with ASP.NET **Data Protection**, whose key
ring lives on disk under `DataProtection:KeysPath` (default `storage/keys`, git-ignored): back it
up with the database — losing it means entering the secrets again. They are never returned by the
API (`hasSecret` only).

> The worker runs in every API instance and its locks are in memory: with several instances,
> enable the mailboxes on a single one.

Endpoints (`Controllers/Tenants/TenantInboundMailboxController.cs`,
`/api/t/{tenant}/settings/inbound-mailboxes` prefix, **TENANT_ADMIN**, `TICKETS` feature):

| Method | Route | Description |
|--------|-------|-------------|
| GET / POST | `/` | List / create |
| GET / PUT / DELETE | `/{id}` | Details / update (empty `secret` keeps the current one) / soft delete |
| POST | `/{id}/test` | Signs in and opens the folders: `{ folder, messageCount, unreadCount }` (502 with the server's error) |
| POST | `/{id}/poll` | Polls now, even when disabled (409 while a poll runs) |
| GET | `/{id}/emails?status=&page=&pageSize=` | Emails read, newest first (`PagedResult`) |
| POST | `/{id}/emails/{emailId}/retry` | Processes a `REJECTED` / `FAILED` email again from its raw copy (e.g. once the sender's account exists) |
| GET | `/{id}/emails/{emailId}/raw` | Downloads the raw `.eml` |

Mailbox body: `{ name, enabled, host, port, security (SSL_ON_CONNECT | START_TLS | NONE),
authMethod, username, secret, microsoftTenantId, clientId, folder, processedFolder, targetPartyId,
defaultSourcePartyId, defaultType, defaultPriority, pollIntervalMinutes (1–1440),
requireSenderAuthentication }`.

Email statuses: `RECEIVED`, `TICKET_CREATED`, `REPLY_ADDED`, `REJECTED`, `FAILED` (with `details`).

## Project tasks

Full specification: [`docs/projects.md`](docs/projects.md), amended by R31–R35 of
[`docs/multi-tenant.md`](docs/multi-tenant.md). Projects belong to a tenant (tenant-filtered,
code `PRJ000001` per tenant), optionally linked to one of its customers, and are seen by its
staff members while the `PROJECTS` feature is on (`ProjectManager.QueryVisible`); creating,
editing and deleting a project needs `PROJECT_MANAGER`. Project categories belong to the tenant
(`/api/t/{tenant}/projects/categories`, `TENANT_ADMIN` or `PROJECT_MANAGER`).

Each project holds a tree of tasks (`ProjectTask`, code `TA000001` per tenant, set by a trigger),
with a per-project category (`TaskCategory`; Other / Frontend / Backend created with the
project), a status, an optional estimate, responsibles (active staff members of the tenant),
booked time (`TimeEntry`), a discussion (`TaskComment`), files (`TaskFile`) and an activity
history (`TaskActivity`). Every staff member who sees the project works on its tasks; only
responsibles book time.

Project endpoints (`Controllers/ProjectController.cs`, prefix `/api/t/{tenant}/projects`):
`GET /` (paged, `search`, `categoryId`, `customerId`, `sort`, `dir`), `GET /options` (customers
and categories of the tenant), `GET /{code}`, `POST /` `{ name, categoryId, customerId? }`,
`PUT /{code}` `{ name, categoryId, customerId? }`, `DELETE /{code}` (the last three:
`PROJECT_MANAGER`).

- **Budget rule**: when a task has an estimate, its direct children's estimates must not add up
  to more (409 `TASK_BUDGET_EXCEEDED`, with `remainingBudgetMinutes` or `minimumEstimateMinutes`).
- **Rolled-up time** (own + descendants) is computed in memory per project
  (`TaskManager.LoadTreeAsync`), never stored.
- **Folders** (`TaskFolder`, nested, ordered) organize the root tasks in the list view only.
- Deleting a task soft-deletes its subtree. Assignments and comments notify the responsibles
  (`TASK_ASSIGNED`, `TASK_COMMENTED`, coalesced per task).

Endpoints (`Controllers/ProjectTaskController.cs`, `Controllers/TaskCategoryController.cs`,
prefix `/api/t/{tenant}/projects/{projectCode}`, staff members, `PROJECTS` feature):

| Method | Route | Description |
|--------|-------|-------------|
| GET / POST | `/task-categories` | List (with task count) / create `{ name }` |
| PUT / DELETE | `/task-categories/{id}` | Rename / delete (409 in use or last one) |
| GET | `/members` | Users who can be made responsible |
| GET / POST | `/tasks` | Every live task, flat / create |
| GET / PUT / DELETE | `/tasks/{taskCode}` | Details / update / delete with subtree |
| PUT | `/tasks/{taskCode}/status` | `{ status }` (board) |
| PUT | `/tasks/{taskCode}/move` | `{ parentCode, position }` (400 cycle, 409 budget) |
| GET / POST | `/tasks/{taskCode}/time-entries` | List / book `{ workDate, minutes, comment }` (responsibles) |
| PUT / DELETE | `/tasks/{taskCode}/time-entries/{id}` | Own entries only |
| GET / POST | `/tasks/{taskCode}/comments` | List / post `{ content }` |
| PUT / DELETE | `/tasks/{taskCode}/comments/{id}` | Own comments only |
| GET | `/tasks/{taskCode}/activities` | History, newest first |
| GET / POST | `/tasks/{taskCode}/files` | List / upload (multipart `files`) |
| GET / DELETE | `/tasks/{taskCode}/files/{id}` | Download / remove (uploader only) |
| GET / POST | `/task-folders` | Folders of the list view, flat / create `{ name, parentId }` |
| PUT / DELETE | `/task-folders/{id}` | Rename / delete (subfolders too; tasks → no folder) |
| PUT | `/task-folders/{id}/move` | `{ parentId, position }` (400 cycle) |
| GET | `/time-entries/export?from=&to=` | Excel export (ClosedXML): a line per root task and day, estimate vs real time, in hours and days (7 h) |

`POST /api/t/{tenant}/notifications/tasks/{taskCode}/read` marks a task's notifications read.

A root task can be created from a ticket visible in the tenant (`ticketNumber` = the tenant's
number on creation; one live task per ticket and tenant, in any project of the tenant).
`GET /api/t/{tenant}/tickets/{number}/task` (`Controllers/TicketTaskController.cs`) returns the
linked task, or the projects where one can be created.

## Audit log

Every action is traced in the append-only `AuditLogs` table (spec R43–R49), readable by super
admins only:

- **Data changes** are collected automatically by `ToriiDbContext.SaveChanges`
  (`Services/Auditing/AuditChangeCollector.cs`): `CREATED`, `UPDATED` (changed fields as
  `{ from, to }`), `DELETED` / `RESTORED` (hard or soft delete), `LINKED` / `UNLINKED` (join rows),
  written **in the same transaction** as the change. Sensitive values (`PasswordHash`, mailbox
  secrets, tokens) are stored as `"(changed)"`, long texts cut to 2 000 characters; notifications,
  refresh tokens, counters and bookkeeping columns (`UpdatedAt`, polling state) are left out.
- **Security events and downloads** go through `AuditWriter` (own DbContext, a failure is only
  logged): `SIGNED_IN`, `SIGN_IN_FAILED` (email typed, never the password), `SIGNED_OUT`,
  `TOKEN_REFRESHED`, `SESSIONS_REVOKED`, `ACCESS_DENIED` (tenant role / feature checks),
  `FILE_DOWNLOADED`, `EXPORTED`.
- Each entry carries the actor (copied name / email), the source (`API`, `INBOUND_EMAIL`,
  `WORKER`, `SEED` — `IAuditContext`, filled by `AuditContextMiddleware`), the tenant, the request
  (method, path, IP, user agent, trace id).
- A PostgreSQL trigger (`TR_AuditLogs_AppendOnly`) rejects updates and deletes, except the daily
  retention purge (`AuditRetentionWorker`, `Audit:RetentionDays`, default 365, `0` = forever),
  itself logged as `AUDIT_PURGED`.

| Method | Route | Description |
|--------|-------|-------------|
| GET | `/api/platform/audit-logs?from=&to=&tenantId=&actorId=&action=&source=&entityType=&entityId=&search=&page=&pageSize=` | Entries, newest first (`action` repeatable, `pageSize` max 200) |
| GET | `/api/platform/audit-logs/{id}` | Entry with its `changes` (JSON) and request details |
| GET | `/api/platform/audit-logs/export?…` | Same filters, CSV (100 000 lines max) |

## Platform administration (SUPER_ADMIN)

Controllers in `Controllers/Platform/*`, protected by
`[Authorize(Roles = PlatformRoles.SuperAdmin)]`. A super admin also has every tenant role in
every tenant (tenant settings), but reads ticket conversations only as a member of a party.

| Method | Route | Description |
|--------|-------|-------------|
| GET / POST | `/api/platform/tenants` | Paged list (`search`) / create `{ name, slug, features?, firstAdminEmail?, firstAdminDisplayName?, firstAdminPassword? }` (default team created, first admin joins it) |
| GET / PUT / DELETE | `/api/platform/tenants/{id}` | Details / update `{ name, isActive }` / soft delete (the slug stays reserved) |
| PUT | `/api/platform/tenants/{id}/features` | `{ features }` |
| GET | `/api/platform/tenants/{id}/parties` | Teams and customers of the tenant (to build cross-tenant edges) |
| GET / POST | `/api/platform/edges` | Cross-tenant edges (`?tenantId=`) / create `{ sourcePartyId, targetPartyId }` |
| PUT / DELETE | `/api/platform/edges/{id}` | `{ isActive }` / soft delete |
| GET | `/api/platform/users?search=&activeOnly=&take=&includeDeleted=` | Accounts (disabled included unless `activeOnly`; `take` default 100, max 500), with `tenantCount` |
| GET / POST | `/api/platform/users[/{id}]` | Details / create `{ email, displayName, password, isSuperAdmin }` (409 if the email exists) |
| PUT / DELETE | `/api/platform/users/{id}` | Update `{ email, displayName, isSuperAdmin, isActive, newPassword? }` / soft delete |

### User administration safeguards

A super admin cannot delete, disable or demote their own account, and the last active
super admin cannot lose that status (409). Disabling or deleting a user revokes their
refresh tokens: their session ends when the current access token expires (≤ 15 min), and
sign-in is refused. Deleting a user releases their email: it becomes
`deleted-{id}-{unix seconds}-{original email}` (original kept for audit, truncated to 256
characters), so the address can be used by a new account right away. The
`ReleaseDeletedUserEmails` data migration applies the same format to accounts deleted
before. The super admin role takes effect on the user's next token refresh; tenant roles at once.

## Tenant settings (TENANT_ADMIN)

Controllers in `Controllers/Tenants/*`, prefix `/api/t/{tenant}/settings`, `[RequireStaff]` +
`[RequireTenantRole(TenantRole.TENANT_ADMIN)]` (super admins included). Soft deletes everywhere.

| Method | Route | Description |
|--------|-------|-------------|
| GET / PUT | `/` | Tenant `{ name }` (slug and features read-only) |
| GET / POST | `/members` | Staff members (`search`) / add by email `{ email, displayName?, password?, roles }` (an unknown email creates the account) |
| GET / PUT / DELETE | `/members/{id}` | Details / `{ isActive, roles }` / remove (also from the teams) — the last active tenant admin is kept, nobody demotes themself |
| GET / POST | `/teams`, `/customers` | Parties of the tenant / create `{ name }` (unique per tenant and kind) |
| GET / PUT / DELETE | `/teams/{id}`, `/customers/{id}` | Details + members / rename / delete (409 while an edge uses it; the last team is kept) |
| POST / DELETE | `/teams/{id}/members[/{userId}]` | `{ userId }` (active staff members only) / remove |
| POST / DELETE | `/customers/{id}/members[/{userId}]` | `{ email, displayName?, password? }` (portal users, by email) / remove |
| GET / POST | `/edges` | Edges touching the tenant (cross-tenant ones read-only) / create an intra-tenant edge `{ sourcePartyId, targetPartyId }` |
| PUT / DELETE | `/edges/{id}` | `{ isActive }` / delete (403 on a cross-tenant edge) |
| … | `/inbound-mailboxes…` | See [Inbound emails](#inbound-emails-tickets-by-email) |

### Ticket configuration: edges

A `TicketEdge` states that a **source** party may send tickets to a **target** party, possibly
of another tenant (cross-tenant edge, managed by super admins). Edges are **directed** (A → B
does not allow B → A) and can be disabled without being deleted (`IsActive`). Database rules:
one live edge per (source, target) pair (unique index filtered on `IsDeleted = false`), no
self-edge (check constraint), and parties referenced by an edge cannot be hard-deleted. An edge
only allows sending while both parties are live and both tenants are active with `TICKETS`
(`TicketEdgeManager.QuerySendable` / `CanSendAsync`).

## Structure

```
ToriiBackend/
├── Torii.slnx
├── dotnet-tools.json            # dotnet-ef 10 (local tool)
└── Torii.Api/
    ├── Program.cs               # DI, EF, JWT, CORS, ProblemDetails, JSON, seed, pipeline
    ├── Controllers/             # Auth, Me, Ticket, Project…, ToriController (base, CurrentTenant)
    │   ├── Platform/            # Tenants, users, account requests, cross-tenant edges (SUPER_ADMIN)
    │   └── Tenants/             # Tenant settings: members, teams, customers, edges, mailboxes, categories
    ├── Data/                    # ToriiDbContext (tenant filters + write guard), UpperCaseEnumConverter, Seeders
    ├── Dtos/                    # Request / response records
    ├── Exceptions/              # ToriiException + Validation/NotFound/Conflict/Forbidden/FeatureDisabled…
    ├── Handlers/                # GlobalExceptionHandler → ProblemDetails
    ├── Json/                    # UPPERCASE enum JSON serialization
    ├── Managers/                # ToriManager (base), Tenant/Party/Ticket/Project/Task… managers
    ├── Models/                  # Entity / TenantEntity (base), Tenant, User, Party, Ticket…
    ├── Services/                # Auth, tokens, file storage, Tenancy/ (context, resolver, filters), InboundMail/
    └── Migrations/
```

## Adding to the business model

1. Create the entities in `Models/` (inherit from `Entity`, or `TenantEntity` for data owned by
   a tenant: it is then tenant-filtered and its `TenantId` set on save). Enums are automatically
   stored as UPPERCASE strings, in the database (`Data/UpperCaseEnumConverter.cs`) as well
   as in JSON (`Json/UpperCaseEnumJson.cs`, integers rejected on input, case ignored); name
   the values in `UPPER_SNAKE` (e.g. `ON_GOING`) to keep word boundaries.
2. Declare them with a `DbSet<>` in `Data/ToriiDbContext.cs` (+ configuration in `OnModelCreating`).
3. `dotnet ef migrations add <Name>` then `dotnet ef database update`.
4. Add a manager (inherits from `ToriManager`) and register it in `Program.cs`.
5. Expose `[Authorize]` controllers under `/api/...` (`/api/t/{tenant}/...` for tenant data, with
   `[RequireFeature]` for a module, `[RequireStaff]` / `[RequireTenantRole]` as needed); throw
   `ToriiException`s for business errors.

All user-facing text (API error messages, ProblemDetails titles) and code comments
are written in English.

## Production build

```bash
cd Torii.Api && dotnet publish -c Release
```

## To do

- [ ] Rest of the business data model
- [ ] Fine-grained roles / permissions if needed
- [ ] Unit tests and CI
- [ ] Harden token storage (httpOnly cookie) before production
