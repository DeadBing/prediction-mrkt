# White-label contract

This document is the normative contract for white-label tenants and their colour schemes. It currently covers persistence and the HTTP surface. There is no host-resolver middleware, worker path or frontend consumer yet: nothing in `apps/web` or `apps/admin` reads these routes, so no TypeScript type, adapter or mock has a white-label shape to keep in sync. The first frontend consumer must add those together with its own tests.

Scope boundary: a white label is **presentation identity**. It does not partition economic state. Markets, events, orders, fills, positions, collateral, wallets, journals, resolutions and settlements stay platform-wide and hold no white-label reference. Introducing one is a separate change that needs its own ADR, migration, backfill and race tests — it must not be smuggled in as a branding follow-up.

## Tables

Schema history: `20260901111357_WhiteLabelBranding`. Both tables are new; the migration adds nothing to existing tables, so old API and worker binaries keep working unchanged during a rolling deploy.

### `whitelabels`

One row per tenant.

| Column | Type | Notes |
| --- | --- | --- |
| `Id` | `uuid` PK | |
| `Slug` | `varchar(63)` | Stable key used by configuration, fixtures and support. Unique. Lowercase letters, digits and hyphens; must start and end alphanumeric. |
| `Name` | `varchar(120)` | Brand name shown to visitors. |
| `Host` | `varchar(253)` NULL | Bare lowercase DNS name (`brand.example.com`). Unique among non-null values. No scheme, port, path or credential. |
| `Status` | `varchar(20)` | `Draft`, `Active` or `Suspended`. |
| `IsDefault` | `boolean` | The fallback tenant rendered for an unmatched host. At most one row is `true`. |
| `DefaultLocale` | `varchar(2)` | `ru` or `en`, default `ru`. |
| `LogoUrl`, `LogoDarkUrl`, `FaviconUrl` | `varchar(2048)` NULL | Blank input is stored as `NULL`, never as an empty string. |
| `SupportEmail` | `varchar(320)` NULL | |
| `CreatedAt`, `UpdatedAt` | `timestamptz` | UTC. |

Indexes: unique `Slug`; unique `Host` filtered on `"Host" IS NOT NULL`; unique `IsDefault` filtered on `"IsDefault"`; non-unique `(Status, Slug)` for operator listings.

Constraints:

- `ck_whitelabels_slug`, `ck_whitelabels_host` — shape is enforced in SQL as well as in the aggregate, because operators and fixtures also write these rows.
- `ck_whitelabels_serving_host` — `Draft` is the only status allowed without a host. An `Active` or `Suspended` tenant with no host would be unreachable.
- `ck_whitelabels_default_active` — only an `Active` tenant may hold `IsDefault`.
- `ck_whitelabels_locale` — `ru` or `en`.

### `colorschemes`

One palette per theme mode per tenant. Cascade-owned by `whitelabels`.

| Column | Type | Notes |
| --- | --- | --- |
| `Id` | `uuid` PK | |
| `WhiteLabelId` | `uuid` FK | `whitelabels(Id)`, `ON DELETE CASCADE`. |
| `Mode` | `varchar(10)` | `Light` or `Dark`; mirrors the public site theme cookie. |
| `Name` | `varchar(120)` | Operator-facing palette name. |
| 14 token columns | `varchar(7)` | `#rrggbb`, lowercase. See the mapping below. |
| `ExtraTokensJson` | `jsonb` NULL | Optional object of additional CSS variable overrides. `NULL` means "no overrides". |
| `CreatedAt`, `UpdatedAt` | `timestamptz` | `CreatedAt` survives a palette replacement; `UpdatedAt` moves. |

Indexes: unique `(WhiteLabelId, Mode)` — a second `Dark` row would make the served theme ambiguous.

Constraints:

- `ck_colorschemes_tokens` — every token column matches `^#[0-9a-f]{6}$`. Values are stored ready to emit as a CSS custom property, so no conversion happens at a rendering boundary.
- `ck_colorschemes_extra_tokens` — `NULL` or a JSON **object**; an array or scalar is rejected.

## Token mapping

The token columns map one to one onto the public site variables in `apps/web/app/globals.css`. Adding a token is a schema change, not a rendering detail; the long tail of derived variables belongs in `ExtraTokensJson` until it earns a column.

| Column | CSS variable |
| --- | --- |
| `Background` | `--bg` |
| `BackgroundSoft` | `--bg-soft` |
| `Surface` | `--panel` |
| `SurfaceRaised` | `--panel-raised` |
| `Border` | `--line` |
| `TextPrimary` | `--text` |
| `TextMuted` | `--muted` |
| `Accent` | `--lime` |
| `AccentHover` | `--lime-hover` |
| `AccentContrast` | `--on-accent` |
| `Positive` | `--success-copy` |
| `Negative` | `--red` |
| `Warning` | `--orange` |
| `Info` | `--cyan` |

## Required behavior

- `Slug` is the identity every other layer should reference. `Host` is the mutable public binding and must not be used as a key.
- A tenant is created `Draft`. `Activate` and `Suspend` require a host. `SetHost(null)` is rejected once the tenant has left `Draft`.
- Only an `Active` tenant can become the fallback. The fallback cannot be suspended while it still holds the role.
- The fallback unique index is filtered and non-deferrable, so it is checked as each row changes. A handover must clear the previous default **and flush that statement** before the new tenant claims the role, inside one transaction. Setting both in a single flush or multi-row `UPDATE` is a defect: row/statement order is not guaranteed and the intermediate state can violate the index.
- A tenant holds at most one palette per mode. Writing a palette for a mode that already exists replaces it in place; it does not accumulate history. If versioned palettes are ever needed, that is a new table, not a relaxed unique index.
- Colour tokens accept `#rgb` and `#rrggbb` in any case on the way in and are normalised to lowercase `#rrggbb`. Shorthand is expanded on write so one stored row always yields exactly one colour.
- Validation happens before the first assignment in `SetBranding` and in palette writes: a rejected value must not leave a half-applied brand or a half-replaced scheme.

## HTTP surface

Implemented in `src/backend/PredictionMarket.Api/WhiteLabelEndpoints.cs`. Reads are public because the first server render of a branded page happens before any session exists; every write is admin-only and CSRF-guarded, because it claims a slug and a host or repaints a live site.

| Route | Auth | Behavior |
| --- | --- | --- |
| `GET /api/whitelabels/{slug}` | public | One `Active` tenant. Branding plus one `colorSchemes` entry per stored mode, each with its `cssUrl`. |
| `GET /api/whitelabels/{slug}/theme.css?mode=dark\|light` | public | That mode's palette as `text/css`. |
| `GET /api/admin/whitelabels` | Admin | Every status with full palettes. Bounded by `limit`, reported next to the true `total`. |
| `POST /api/admin/whitelabels` | Admin + CSRF | Creates a `Draft` tenant. |
| `PUT /api/admin/whitelabels/{id}` | Admin + CSRF | Full mutable representation, including the target status. |
| `POST /api/admin/whitelabels/{id}/colorschemes` | Admin + CSRF | Upsert of one mode's palette. |

Required behavior:

- Only `Active` is public. A draft or suspended tenant is `404` on both public routes, so a guessed slug cannot reveal an unpublished brand or keep a withdrawn one alive.
- Creation always lands in `Draft`. Activation is a separate, explicit `PUT`, because an active tenant starts serving a host to real visitors.
- `Draft` is a one-way starting state. A served tenant asking for `Draft` is `409 whitelabel_cannot_return_to_draft`; rewinding it would make its host optional again.
- A taken slug or host is `409 whitelabel_slug_taken` / `409 whitelabel_host_taken`. The pre-check exists for a clear message; the unique indexes are what hold under two concurrent operators, and a unique violation is mapped to the same code rather than surfacing as a 500.
- The palette write is an upsert on `mode` and reports `created` so a client can tell a first save from a replacement.
- An unknown numeric `mode` is `400 unknown_colorscheme_mode`; an unknown numeric `status` is `400 unknown_whitelabel_status`. The aggregate also rejects undefined palette modes. Suspending a hostless draft is a domain rejection (`400`), before persistence.
- Override names must be unique after trimming and case folding. A collision returns `400 colorscheme_token_invalid` with the second offending key, leaving the stored palette unchanged.
- `IsDefault` is deliberately **not** writable over HTTP. For an operational handover, release and claim with separate statements in one transaction. The table lock serializes these rare handovers with other tenant writes; a missing/inactive target changes nothing. The final `UPDATE` must report one affected row for a successful handover:

  ```sql
  BEGIN;
  LOCK TABLE whitelabels IN SHARE ROW EXCLUSIVE MODE;
  UPDATE whitelabels SET "IsDefault" = FALSE
  WHERE "IsDefault" AND EXISTS (
    SELECT 1 FROM whitelabels WHERE "Id" = :id AND "Status" = 'Active');
  UPDATE whitelabels SET "IsDefault" = TRUE WHERE "Id" = :id AND "Status" = 'Active';
  COMMIT;
  ```

## The stylesheet response

`GET /api/whitelabels/{slug}/theme.css` answers `text/css; charset=utf-8` with exactly one rule:

```css
/* premarex white label partner-one / dark */
:root[data-theme="dark"] {
  --bg: #080b0d;
  /* … the remaining named tokens, then the validated overrides … */
}
```

- The selector is scoped to the mode, so both stylesheets can be linked at once and the document's own `data-theme` decides which applies. That attribute is the same one `apps/web/lib/theme.ts` sets.
- **Link order matters.** `:root[data-theme="dark"]` has the same specificity as the corresponding rule in `apps/web/app/globals.css`, so the tenant stylesheet must come after it or it will lose.
- `Cache-Control: public, max-age=60` and a weak `ETag` derived from the scheme's `updatedAt`. `If-None-Match` yields `304`, so a page load after an operator edit refetches and every load before it does not.
- An absent `mode` serves `dark`, matching `defaultTheme` in `apps/web/lib/theme.ts`. An unparsable value is `400 unknown_colorscheme_mode`. A mode the tenant has no palette for is `404`, which is the frontend's signal to keep its built-in palette.

### Overrides are colour literals only

`extraTokens` is validated on write (`400 colorscheme_token_invalid`, naming the offending key) **and** re-validated on render. Both checks are required: this response is executed by the browser as a stylesheet, and a row can also arrive by hand or from an older release. A name must match `--[a-z0-9][a-z0-9-]*`; a value must be a hex literal or `rgb()`/`rgba()` over digits and separators. That excludes `;`, `}`, quotes, comments and `url(` by construction rather than by blocklist — an unchecked value could otherwise close the rule and inject selectors or an outbound `url()` callback. Render-time filtering drops an unsafe token silently instead of failing the page; the write path is what reports it.

## Persisting a palette

`WhiteLabel.SetColorScheme` returns `(Scheme, Created)`, and a persistence caller **must add a created scheme to its own set**. The aggregate assigns the identifier up front, so a change tracker that meets the child only through the tenant's navigation reads the populated key as an existing row and issues an `UPDATE` for a row that was never inserted — a `DbUpdateConcurrencyException` on the first palette of any already-saved tenant. `PostgresWhiteLabelSchemaTests.A_palette_reached_only_through_the_tenant_navigation_is_never_inserted` pins that failure mode so the explicit add is not simplified away.

## Rollback

`Down` drops both tables. No market, order, fill, journal, resolution or settlement row references a white label, so the rollback loses branding an operator entered and nothing economic or auditable. Once a tenant resolver or a frontend surface depends on these tables, that assessment has to be revisited in this document and in the migration comment together.

## Tests

- `tests/backend/PredictionMarket.Domain.Tests/WhiteLabelBrandingTests.cs` — aggregate invariants, slug/host/colour normalisation, per-mode replacement.
- `tests/backend/PredictionMarket.Infrastructure.Tests/WhiteLabelConfigurationTests.cs` — table names, nullability, filtered unique indexes and check-constraint SQL from the relational model.
- `tests/backend/PredictionMarket.Infrastructure.Tests/PostgresWhiteLabelSchemaTests.cs` — real PostgreSQL: upgrade from `20260814101051_NaturalMarkets` with existing catalog rows, uniqueness, check constraints, fallback handover, cascade delete, and the insert/replace behavior of a palette written to an already-saved tenant. Every test returns without asserting when `ConnectionStrings__Postgres` is absent, so this file is not uniqueness or migration coverage unless a real connection was supplied.
- `tests/backend/PredictionMarket.Api.Tests/WhiteLabelContractTests.cs` — endpoint contract: identity normalisation, conflict codes, status transitions, palette upsert, override rejection at the boundary and at render time, stylesheet content, `ETag`/`304`, and the bounded admin catalog.
- `tests/backend/PredictionMarket.Api.Tests/AuthenticationBoundaryTests.cs` — every white-label write is refused for an anonymous caller.
