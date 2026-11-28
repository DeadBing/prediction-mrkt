# ADR 0004: White-label tenancy for clients, administrators and catalog visibility

Status: accepted and implemented, 2026-10-18 (migration `20261018121120_WhiteLabelTenancy`). The contract cleanup listed at the end is still pending.

## Context

Two specifications extend white labels: the "White Label Admin Panel" specification and the market-visibility part of the "White Label Settings" specification. Together they ask for three things:

- every client belongs to the white label (WL) it registered on;
- one admin panel serves the platform and every WL, and each WL's staff see and change only their own WL's data;
- a WL can narrow which event categories and events its site shows.

The isolation must be enforced on the backend, on every request. A changed URL, request ID, frontend parameter or direct API call must not reach another WL's data.

Before this change a white label was presentation identity only (see [the white-label contract](../white-label-contract.md)). Users, wallets and orders held no WL reference, and the brand page was the platform home page with different paint. Administrators were `users` rows with `Role = Admin`, optionally with `IsSuperAdmin`. There was no permission model.

Product decisions taken with the owner on 2026-10-18:

- **WL ID, not host.** A client is bound to a WL ID. Today the WL is known from the route `/white-labels/{id}/...`. Later a manually created custom domain will map to the same ID through a database lookup, so nothing keyed on WL ID changes when domains arrive.
  - The plain platform routes (`/register`, `/login`, ...) belong to the Premarex platform WL, an ordinary `whitelabels` row with the fixed ID `6f1b8c9e-0000-4000-8000-000000000001`.
  - The WL reference of a client is therefore never null.
- **One account, many clients.** A person has one login account. Each WL they register on gives them a separate client with its own wallet, orders, positions, KYC, support chats, sessions and payments.
  - Registering on a second WL with an existing email requires that account's password (or Google sign-in).
  - Only platform administrators can see that one account has clients on several WLs.
- **Welcome grant per client.** Every new client receives the welcome grant, including a second or later client of the same account.
- **Self-trade prevention stays per client.** Two clients of one account on different WLs may trade with each other.
- **Leaderboard and public profiles per WL.** Each WL sees only its own clients, and a handle is unique within its WL.
- **Markets stay shared.** Order books and liquidity are platform-wide. Visibility is set at two levels:
  - the platform decides which categories and events each WL may use;
  - the WL narrows that set further.

  Everything is visible by default. The rest of the White Label Settings specification (custom domain, DNS, SSL, general settings, email verification) is out of scope.
- **Separate administrator accounts.** Administrators are stored in their own table and are not trading clients.
  - Everyone signs in at the same `/admin`. The URL never carries a WL ID: the WL and the permissions come from the administrator's account.
  - Roles carry permissions. The super admin manages administrators of every WL; a WL Owner manages the staff of their own WL.
- **Owner rights.** The WL Owner has the full set of permissions within their WL, as the specification says, with one exception: only the super admin changes WL status, host and the site switch. If an Owner suspended their own WL, they would lock themselves out.
- **New WLs.** A WL is still created through the constructor. The super admin then adds its Owner in Administrators.
- **Deactivation.** A suspended or switched-off WL does not exist for anyone except the platform:
  - its site is unavailable;
  - its clients can neither register nor sign in;
  - its administrators are locked out;
  - active orders of its clients are cancelled automatically.
- **Statistics.** WL statistics, including Profit & Loss, are the existing statistics filtered to that WL's clients. Revenue sharing between WLs is out of scope.

## Decision

### Tenant reference

- `users` stays the **client** table, and `users.Id` stays the identity that every wallet, order, fill, position, journal, KYC, support, session, login, payment, risk-alert and dispute row already references. Nothing economic is re-keyed.
- `users` gains `WhiteLabelId` (`NOT NULL`, foreign key to `whitelabels`, `ON DELETE RESTRICT`, immutable after creation). The migration backfills every existing client to the platform WL.
- A client's WL is derived only through `users.WhiteLabelId`. The one copy is `user_profiles.WhiteLabelId`, an immutable denormalisation that backs the per-WL handle index.
- **The platform WL.** The migration inserts the platform row (slug `premarex`, or `premarex-platform` when that slug is taken, status `Active`) when it is absent.
  - `ck_whitelabels_serving_host` exempts it from the host requirement, because it is served by the platform's own routes.
  - `ck_whitelabels_platform_served` and the domain keep it active and never switched off.
- Markets, events, outcomes, collateral, resolutions, settlements, market-making state, Treasury and system accounts remain platform-wide. A trade between clients of different WLs is ordinary participant-to-participant matching under [ADR 0001](0001-trading-and-collateral.md).

### Request context

- **Public API.** A public API request names its WL in the `X-Premarex-White-Label` header: a WL ID, or `platform`.
  - The web `proxy.ts` sets it for every page request from the path (`/white-labels/{id}/…` or not) and overwrites a browser-supplied value. The server adapter forwards it to the API; the browser adapter adds it to every request.
  - An absent header selects the platform for catalog reads and registration, and applies no session check, so non-browser clients keep working.
  - When custom domains arrive, a host lookup produces the same ID.
- **Requested WL is only a selector.** It chooses the catalog filter, the leaderboard, profiles and the registration target. It never grants access to data. Authenticated data is always selected by the session's client, and that client's WL is authoritative.
- **Session mismatch.** A session whose client's WL differs from the requested WL is anonymous for that request; the cookie is not deleted.
  - On the shared origin, signing in on a brand therefore replaces the platform session, and the reverse.
  - Separate domains will remove this limitation without a model change.
- **Who may register.** Registration and joining require an active WL and an operational platform. A draft supports preview and sign-in for existing clients. Provisioning checks the platform safety gate and the locked brand before issuing a grant. A suspended or switched-off WL returns HTTP 404.
- **Brand routes.** `/white-labels/{id}` serves `register`, `login`, `portfolio`, `leaderboard`, `about`, `how-it-works`, markets, events and profiles by re-exporting the platform pages under the brand layout. Internal links, router navigation and server redirects keep the brand prefix (`SiteLink`, `useSitePath`, `serverSitePath`), so navigating within a brand never drops its WL context.

### Accounts and clients

- A new `accounts` table holds login credentials: email, normalized email, password hash and the password-login flag. Its unique normalized email (for password logins) replaces the former `users` index.
  - `users` gains `AccountId` (`NOT NULL`). A unique index on `(AccountId, WhiteLabelId)` allows at most one client per WL.
  - The migration creates one account per existing client **with the same ID** and copies its credentials, so existing session cookies keep their credential version.
  - `users.Email`, `NormalizedEmail` and `PasswordLoginEnabled` stay as copies for client listings. The legacy `users.PasswordHash` column is kept but no longer written or mapped, so binaries of the previous release can still read it during the rollout.
  - `user_external_logins` stays keyed by the client that first used the provider identity; the account is resolved through it.
- **Handle uniqueness** becomes `(WhiteLabelId, Handle)`. `/api/profiles/{handle}` and `/api/leaderboard` are filtered by the requested WL.
- **Sign-in.** Sign-in verifies the account's credentials, then selects the account's client on the requested WL. The session cookie keeps identifying a client (`users.Id`), so the existing `userId`-based authorization keeps working.
- **Account without a client on this WL.**
  - Registration with that email is `409 account_exists_join_required`; password sign-in is `409 white_label_join_required`.
  - `POST /api/auth/join` requires the account's password. It creates the client with its wallet and welcome grant in one transaction, serialized on the account row lock and the unique index, and is idempotent.
  - A verified Google identity linked to the account creates the client directly.
- **Blocking.**
  - A WL administrator blocks a client, which affects that WL only.
  - `accounts.IsBlocked` blocks every client of an account; it is reserved for the platform.
- **Credential changes.** A password belongs to the account; changing it changes the credential version of every client session of that account.

### Administrators, roles and permissions

- **Tables.**
  - `admin_accounts`: credentials, display name, `Status` (`Active`/`Disabled`), `WhiteLabelId` (`NOT NULL`), `RoleId`, `IsSuperAdmin`.
  - `admin_roles`: system roles (`WhiteLabelId` null, fixed IDs and keys) and custom roles of one WL with a `text[]` permission list.
- **Super admin.** `IsSuperAdmin` grants every permission on every WL. A super admin belongs to the platform WL.
- **Permission catalog.** A closed catalog in code (`AdminPermissions`):
  - WL permissions: `dashboard.read`, `users.read|manage`, `documents.read|manage`, `support.read|manage`, `sessions.read|manage`, `crosses.read`, `payments.read|manage`, `risk.read|manage`, `statistics.read`, `markets.read`, `market-visibility.manage`, `wl-settings.manage`, `admins.read|manage`.
  - Platform-only permissions: `platform.markets`, `platform.operations`, `platform.market-making`, `platform.white-labels`, `platform.risk-rules`.

  An unknown key is rejected on write. A platform-only permission is effective only for an administrator of the platform WL, whatever a stored row says.
- **System roles.** Shared by every WL; their permissions come from the catalog, the rows only anchor foreign keys:
  - Owner: all WL permissions;
  - WL Admin: all except `wl-settings.manage`; it cannot manage an Owner;
  - Support, Finance, Risk Manager, Market Manager and Viewer/Analyst, following the specification's descriptions;
  - Platform administrator: every permission, assignable on the platform WL only.

  Custom roles belong to one WL.
- **Owner assignment.** Only the super admin assigns, changes or disables an Owner.
- **No escalation.** `admins.manage` cannot grant a permission the actor does not hold, cannot reach another WL, and cannot change the actor's own role or status. Only a super admin changes a super admin.
- **Platform-only actions.** Market creation, lifecycle, resolution, settlement, corrections and dispute decisions; market making and trading fees; WL publication and the site switch; platform safe-stop; risk-rule configuration; automation reads, background jobs and the system log. WL roles read markets, resolutions and their own clients' disputes.
- **Admin sign-in.** `/api/admin/auth/{csrf,login,logout,me}` and the `prediction_market_admin_session` cookie.
  - The default authentication scheme forwards every `/api/admin/*` request to the administrator cookie and every other request to the client cookie, so a client session never satisfies an administrator policy and each antiforgery token is bound to its own identity.
  - Cookie validation re-reads the administrator and its role on every request and rebuilds the permission claims. Disabling, a role or permission change, a password change or deactivating the WL takes effect immediately.
- **Migrating existing administrators.**
  - Every `Role = Admin` user is copied into `admin_accounts` with **the same ID**, its credentials, the platform WL, the platform-administrator role and its `IsSuperAdmin` flag.
  - Every other user referenced by an administrator actor column is copied as a disabled, credential-less administrator with the same ID.
  - The actor foreign keys of `dispute_decisions`, `resolution_corrections`, `resolution_incidents`, `market_maker_capital_proposals`, `market_making_settings_history` and `risk_profiles` are re-pointed to `admin_accounts`. `support_messages.AuthorId` holds either a client or an administrator and no longer has a foreign key; the conversation still ties every message to its client.
  - Because the IDs are preserved, immutable audit history is not rewritten and the two-person rules compare the same identities. Automation actors are now the earliest active platform administrator.
- **Retired promotion.** `POST /api/admin/users/{id}/promote-admin` returns `410 admin_promotion_retired`. Former administrator client rows keep `Role = Admin` so historical statistics stay stable; such a row is an ordinary client and never opens the admin panel.

### Isolation enforcement

- **One scope per request.** `AdminScope` is read from the administrator session: its WL, the super-admin flag and the permission set.
  - An administrator of the platform WL sees every WL and may pass `whiteLabelId` to narrow client views, disputes and administrators.
  - For a WL administrator the scope is fixed to its WL; a client-supplied WL parameter is ignored.
- **Lists.** Every `/api/admin/clients/*` list, the dashboard and statistics query `ClientReadModels.Users(db, now, scope)`, so a client of another WL is never part of the queried set.
- **Lookups by ID.** Every handler that reaches a client, document, chat, session, payment or risk alert by ID checks the client's WL against the scope. A row outside the scope is `404`, exactly like a missing row.
- **Cross-WL data.** Login attempts that matched no client are platform-only. Crosses for a WL administrator only match clients of the same WL; platform administrators additionally see the `Account` match (the same person's clients on other WLs). Shared IP, device and identity risk rules count distinct accounts, so one person on several WLs is not a multi-account signal by itself. The market monitor identifies only the scope's own clients.
- **Brand settings.** `/api/admin/whitelabels/{id}` reads and branding writes reach only the administrator's own WL for a WL administrator; changing status or host requires the super admin.
- **Tests.** `UserAdministrationTests.WhiteLabelTenancy` covers registration and joining, the session-mismatch rule, deactivation, an Owner reaching another WL by list filter, path ID, body ID and direct call, role limits and escalation, and catalog visibility.

### Catalog visibility

- **Storage.**
  - `whitelabels.MarketsEnabled` is the platform-level switch for the whole catalog.
  - `whitelabel_category_access` and `whitelabel_event_access` store `AllowedByPlatform` (written with `platform.white-labels`) and `EnabledByTenant` (written with `market-visibility.manage`).
  - A missing row means allowed and enabled, so new categories and new automated events appear without provisioning rows.
- **Visibility rule.** An event is visible on a WL when `MarketsEnabled` holds and both switches are on for its category and for the event.
- **Where it applies.** `/api/catalog/categories`, `/api/catalog/events`, `/api/home` and `/api/markets` omit hidden categories and events for the requested WL. A market or event reached by its ID stays readable.
- **Hiding never traps funds.** On a hidden market:
  - the WL's clients keep it in their portfolio and can open it;
  - they can still cancel orders and SELL owned inventory;
  - settlement and payout proceed;
  - only new BUY orders from that WL's clients are rejected (`409 market_not_available`).

  The BUY check runs in the order endpoint before the order command. Visibility is presentation configuration, not economic state: a change racing an order at worst admits one BUY placed a moment before it, which is the same outcome as placing it a moment earlier, and every economic invariant is still enforced under the market lock.

### Deactivation

- **What triggers it.** A WL is deactivated when it becomes `Suspended` or switched off (`DisabledAt` set). Only the super admin can do either, and the platform WL can do neither.
- **Immediate effect.** Its public reads, including the preview read, are `404`. Registration, sign-in and joining are refused. Existing client and administrator sessions fail validation on their next request.
- **Order cancellation.** Active orders of the WL's clients are cancelled through `IOrderCommandService.CancelAsync`, the same path an operator block uses:
  - right after the suspension or switch-off commits;
  - and by `WhiteLabelDeactivationService` every minute. The pass needs no job row: a finished cancellation is no longer found, and a re-activated WL is no longer selected.

  Cancellation remains allowed under platform safe-stop, because it releases risk. Positions stay and settle normally.
- **Re-activation.** Re-activating restores access. Cancelled orders are not restored.

## Consequences

- Wallets, journals and order books keep their accepted invariants. Isolation comes from scoping reads and commands by the client's WL, not from partitioning economic tables. No new market or advisory lock is introduced. Administrator row locks (`admin_accounts … FOR UPDATE`) take exactly the position the actor's former `users` row lock had in the market-maker and dispute protocols, so no acquisition order is reversed.
- One person can hold several funded clients, and the welcome grant is paid per client. Multi-WL registration is a known Treasury exposure accepted by product decision. The platform's cross-account view of crosses is the control for it.
- A shared origin can hold only one client session at a time. Custom domains remove that limitation.
- **Migration.** The upgrade is additive with a backfill and keeps the legacy `users` columns. `Down` fails closed with a diagnostic once a WL client, a further client of an account, or an administrator without a client row exists; before that it restores credentials and actor foreign keys.
- **Rolling deploy.** Old binaries authenticate clients and administrators through `users` and ignore the new tables. Drain them before creating administrators, enabling WL registration, or joining a second WL. A new password client is not readable by an old binary, which never wrote `accounts`.
- The [white-label contract](../white-label-contract.md), the [API contract](../api-contract.md) and the [admin panel contract](../admin-panel-contract.md) describe the resulting surfaces.

## Pending cleanup

After every API and worker binary runs this release:

- drop `users.PasswordHash`, and `Role`/`IsSuperAdmin` once legacy statistics no longer read them;
- decide whether `support_messages` gets an explicit operator-author column with its own foreign key.

The admin brand selector returns the brand name, ID, platform flag and deactivation flag within the administrator’s tenant scope. A platform Market Manager can select a brand for catalog visibility using this selector. Staff administration and its detailed brand list retain their own permissions.
