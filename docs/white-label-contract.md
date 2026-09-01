# White-label contract

This document is the normative contract for white-label tenants and their colour schemes. It currently covers the persistence layer only: the schema exists, no API endpoint, worker path, resolver middleware or frontend surface reads it yet. Anything added on top of these tables must keep the invariants below and update this document in the same change.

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
- A tenant is created `Draft`. `Activate` requires a host. `SetHost(null)` is rejected once the tenant has left `Draft`.
- Only an `Active` tenant can become the fallback. The fallback cannot be suspended while it still holds the role.
- The fallback unique index is filtered and non-deferrable, so it is checked per statement. A handover must clear the previous default **and flush that statement** before the new tenant claims the role, inside one transaction. Setting both in a single flush is a defect: statement order is not guaranteed and the intermediate state violates the index.
- A tenant holds at most one palette per mode. Writing a palette for a mode that already exists replaces it in place; it does not accumulate history. If versioned palettes are ever needed, that is a new table, not a relaxed unique index.
- Colour tokens accept `#rgb` and `#rrggbb` in any case on the way in and are normalised to lowercase `#rrggbb`. Shorthand is expanded on write so one stored row always yields exactly one colour.
- Validation happens before the first assignment in `SetBranding` and in palette writes: a rejected value must not leave a half-applied brand or a half-replaced scheme.

## Rollback

`Down` drops both tables. No market, order, fill, journal, resolution or settlement row references a white label, so the rollback loses branding an operator entered and nothing economic or auditable. Once a tenant resolver or a frontend surface depends on these tables, that assessment has to be revisited in this document and in the migration comment together.

## Tests

- `tests/backend/PredictionMarket.Domain.Tests/WhiteLabelBrandingTests.cs` — aggregate invariants, slug/host/colour normalisation, per-mode replacement.
- `tests/backend/PredictionMarket.Infrastructure.Tests/WhiteLabelConfigurationTests.cs` — table names, nullability, filtered unique indexes and check-constraint SQL from the relational model.
- `tests/backend/PredictionMarket.Infrastructure.Tests/PostgresWhiteLabelSchemaTests.cs` — real PostgreSQL: upgrade from `20260814101051_NaturalMarkets` with existing catalog rows, uniqueness, check constraints, fallback handover and cascade delete. Every test returns without asserting when `ConnectionStrings__Postgres` is absent, so this file is not uniqueness or migration coverage unless a real connection was supplied.
