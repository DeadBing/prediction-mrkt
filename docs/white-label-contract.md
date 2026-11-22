# White-label contract

This document is the normative contract for white-label tenants and their colour schemes. It covers persistence, the HTTP surface, and the three frontend surfaces: the public constructor, the brand landing page, and the operator catalog. There is still no host-resolver middleware and no worker path — a brand is reached by its identifier, never yet by the request host.

Scope boundary: a white label is **presentation identity**. It does not partition economic state. Markets, events, orders, fills, positions, collateral, wallets, journals, resolutions and settlements stay platform-wide and hold no white-label reference. Introducing one is a separate change that needs its own ADR, migration, backfill and race tests — it must not be smuggled in as a branding follow-up.

[ADR 0004](adr/0004-white-label-tenancy.md) is that separate decision. It binds every client (`users` row) to a white label and scopes administrators, permissions and catalog visibility by white label, while markets, order books, collateral, resolutions and settlements stay platform-wide. Until each of its phases lands, this document describes the current behaviour; each phase updates the affected section here.

## Tables

Schema history: `20260901111357_WhiteLabelBranding` created both tables; `20260908141357_WhiteLabelOwner` added the nullable `OwnerUserId`; `20261017121002_WhiteLabelVisibility` added the nullable `DisabledAt` and `ck_whitelabels_default_enabled`. All are additive, so old API and worker binaries keep working unchanged during a rolling deploy, and the upgrade adopts existing operator-created tenants as ownerless — which is exactly what they are.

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
| `DisabledAt` | `timestamptz` NULL | When an operator switched the brand off the site; `NULL` while it is shown. Independent of `Status` and `Host`. |
| `OwnerUserId` | `uuid` NULL | The participant who built this brand in the constructor; null for an operator-created tenant. FK to `users`, `ON DELETE RESTRICT`, non-unique index filtered on `"OwnerUserId" IS NOT NULL`. |
| `CreatedAt`, `UpdatedAt` | `timestamptz` | UTC. |

`OwnerUserId` authorises editing an own draft and nothing else. It grants no rights over a served tenant and it is not an economic relationship: a brand carries no markets, wallets or journals. The FK restricts rather than cascades or nulls, because a participant account is blocked and never deleted, and a brand an operator may already have reviewed must not disappear or silently become ownerless.

Indexes: unique `Slug`; unique `Host` filtered on `"Host" IS NOT NULL`; unique `IsDefault` filtered on `"IsDefault"`; non-unique `(Status, Slug)` for operator listings; non-unique `OwnerUserId` filtered on `"OwnerUserId" IS NOT NULL`.

Constraints:

- `ck_whitelabels_slug`, `ck_whitelabels_host` — shape is enforced in SQL as well as in the aggregate, because operators and fixtures also write these rows.
- `ck_whitelabels_serving_host` — `Draft` is the only status allowed without a host. An `Active` or `Suspended` tenant with no host would be unreachable.
- `ck_whitelabels_default_active` — only an `Active` tenant may hold `IsDefault`.
- `ck_whitelabels_default_enabled` — a tenant switched off the site may not hold `IsDefault`.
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

Implemented in `src/backend/PredictionMarket.Api/WhiteLabelEndpoints.cs`. Reads are public because the first server render of a branded page happens before any session exists. Publishing is admin-only, because it claims a slug and a host or repaints a live site; a participant may build and preview an unpublished draft, and nothing more.

| Route | Auth | Behavior |
| --- | --- | --- |
| `GET /api/whitelabels/{slug}` | public | One `Active` tenant. Branding plus one `colorSchemes` entry per stored mode, each with its `cssUrl`. |
| `GET /api/whitelabels/{slug}/theme.css?mode=dark\|light` | public | That mode's palette as `text/css`. |
| `GET /api/whitelabels/preview/{id}` | public | One brand by identifier in `Draft` or `Active`, with full palettes; a suspended or switched-off brand is `404`. |
| `POST /api/whitelabels/drafts` | User + CSRF + rate limit | Creates a `Draft` owned by the caller, brand and palettes in one request. |
| `PUT /api/whitelabels/drafts/{id}` | User + CSRF + rate limit | Replaces an own `Draft`. |
| `GET /api/admin/whitelabels` | Admin | Every status with full palettes and the author, bounded by `limit` next to the true `total`. A white-label administrator receives only its own brand. |
| `GET /api/admin/whitelabels/{id}` | Admin | One tenant in any status, in exactly the catalog row shape; `404` when absent. |
| `POST /api/admin/whitelabels` | Admin + CSRF | Creates a `Draft` tenant. |
| `PUT /api/admin/whitelabels/{id}` | `wl-settings.manage` + CSRF | Full mutable representation, including the target status. Only the super admin may change status or host; a white-label administrator reaches only its own brand. |
| `POST /api/admin/whitelabels/{id}/colorschemes` | Admin + CSRF | Upsert of one mode's palette. |
| `POST /api/admin/whitelabels/{id}/media/{logo\|logo-dark\|favicon}` | Admin + CSRF + rate limit | Stores one brand image and returns `{ mediaUrl }`; does not change the brand. |
| `POST /api/admin/whitelabels/{id}/disable` | Super admin + CSRF | Switches the brand off the site and cancels its clients' active orders; returns `{ id, disabledAt }`. |
| `POST /api/admin/whitelabels/{id}/enable` | Super admin + CSRF | Puts it back on the site; returns `{ id, disabledAt: null }`. |
| `GET/PUT /api/admin/whitelabels/{id}/catalog-access…`, `PUT …/markets-enabled` | see [ADR 0004](adr/0004-white-label-tenancy.md) | Trading Settings: which categories and events the brand shows. |

Required behavior:

- Only `Active` is public. A draft or suspended tenant is `404` on both public routes, so a guessed slug cannot reveal an unpublished brand or keep a withdrawn one alive.
- The **site switch** is separate from publication and needs no host, so it works for drafts too. A brand with `DisabledAt` set is `404` on all three public reads — slug, `theme.css` and preview — exactly like an unknown brand, so the link does not reveal that it exists; the web brand route then renders its normal not-found page. Admin reads still return it with `disabledAt`, and constructor writes are unaffected. `disable` and `enable` take the brand row lock like every other brand write and are idempotent: repeating `disable` keeps the original `disabledAt`. Switching off the fallback tenant is `409 whitelabel_default_cannot_be_disabled`, and a switched-off tenant cannot be made the fallback (domain rule and `ck_whitelabels_default_enabled`). Enabling restores the brand exactly as it was; nothing else changes.
- Creation always lands in `Draft`. Activation is a separate, explicit `PUT`, because an active tenant starts serving a host to real visitors.
- `Draft` is a one-way starting state. A served tenant asking for `Draft` is `409 whitelabel_cannot_return_to_draft`; rewinding it would make its host optional again.
- A taken slug or host is `409 whitelabel_slug_taken` / `409 whitelabel_host_taken`. The pre-check exists for a clear message; the unique indexes are what hold under two concurrent operators, and a unique violation is mapped to the same code rather than surfacing as a 500.
- The palette write is an upsert on `mode` and reports `created` so a client can tell a first save from a replacement.
- An unknown numeric `mode` is `400 unknown_colorscheme_mode`; an unknown numeric `status` is `400 unknown_whitelabel_status`. The aggregate also rejects undefined palette modes. Suspending a hostless draft is a domain rejection (`400`), before persistence.
- Override names must be unique after trimming and case folding. A collision returns `400 colorscheme_token_invalid` with the second offending key, leaving the stored palette unchanged.
- The admin media upload never writes the brand: the operator saves the returned URL with the row-locked `PUT`. It stores the same immutable content versions as the constructor (see "Image versions and concurrent publication"), so an unsaved upload cannot repaint a served brand. Any tenant status is accepted. `logo-dark` is stored under the `logo` file name — the version ID already separates it from the light logo, and every API instance accepts that name during a rolling deploy. The tenant is checked before and re-read after the storage I/O, without holding locks; an unknown asset or tenant is `404`.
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

## The self-service constructor

A participant may build and preview a brand; only an operator may publish one. That split is the whole authorisation model here, and every rule below follows from it.

- A constructor save requires a signed-in participant (`AuthPolicies.User`), CSRF, and passes a dedicated rate-limit policy. The page is public and writes rows, so it must not be an anonymous, unbounded growth path.
- `WhiteLabel.CreateDraft` takes no host and cannot leave `Draft`. There is no request field for status, host or `IsDefault`; a self-service creation can never begin serving a domain.
- The brand and every palette travel in **one** request, so a click stores the whole brand or none of it. An empty palette list is `400 colorscheme_palette_required`, an undefined mode is `400 unknown_colorscheme_mode`, and a repeated mode is `400 colorscheme_duplicate_mode`; all are checked before the first palette is applied.
- One author may keep at most `MaximumDraftsPerUser` (20) drafts, then `409 whitelabel_draft_limit_reached`. Creation takes a `ReadCommitted` transaction and locks the author's `users` row with `FOR UPDATE` **before** counting, keeping that lock through insertion and commit. Two simultaneous saves cannot both claim the last slot; another author's saves remain independent.
- Slugs: an explicit `slug` is taken at face value and conflicts with `409 whitelabel_slug_taken`; a derived one is transliterated from the brand name and disambiguated with a short suffix, because a key the participant did not choose should not block the save. Cyrillic is transliterated rather than stripped — the platform's copy is Russian, so «Мой Бренд» must not collapse to an empty key.
- A draft the caller does not own, and one an operator has already published, are both reported as `404`. The identifier is the only capability, and a distinct "not yours" would confirm that somebody else's brand lives at this address. Publication therefore ends the author's edit rights, by design. Draft updates, operator updates/publication and palette upserts take a `ReadCommitted` transaction and lock the `whitelabels` row with `FOR UPDATE` **before** loading and validating the aggregate. The parent lock remains held through all palette writes and commit. Publication either waits for the complete draft update, or commits first and the waiting author gets `404` without changing any palette.
- Re-saving replaces the linked draft rather than accumulating near-identical brands. Designing a second theme **adds** a palette instead of replacing the first, so a brand can end up with both a dark and a light scheme without its author filling in a theme they never asked for.
- The constructor accepts the logo and favicon as files only; it exposes no URL fields. On save it creates or updates the draft, uploads the selected JPEG, PNG, WebP or GIF file (up to 5 MiB) to that owned editable draft, then writes the returned public media URL back to the branding. The upload route reports a stranger's, missing or published draft as `404`, matching the draft update capability boundary.

### Image versions and concurrent publication

Constructor and admin uploads write `white-labels/{versionId}/{logo|favicon}.{extension}`. The version ID is a UUIDv8 derived from SHA-256 over the draft ID and file bytes; the asset name and extension remain in the object key. Equal retries reuse a key, while changed content receives a different key and cannot overwrite bytes already referenced by a published brand. UUIDv8 also separates these keys from the legacy UUIDv4 draft IDs. A media URL is opaque to clients; the response remains `{ mediaUrl }`.

The upload validates ownership before I/O, holds no database locks while reading or storing the file, and queries fresh ownership/status after I/O. Publication during upload returns `404`; the uploaded but unattached version may remain in storage and can be collected by a future orphan-retention job. Only the locked draft update attaches a returned URL, so publication between upload and attachment also refuses the late save. Old URLs, including `?v=` cache tokens, stay readable and their objects are never rewritten by the new uploader.

### Lock order and rollout

Branding has no economic mutations and uses no market/advisory locks. Creation locks only the owner and then inserts a new aggregate; existing-brand commands lock the brand then its palettes, and never request a user lock afterwards. The SQL fallback handover already takes a table lock before its row updates; it acquires no user locks. These paths introduce no reversed acquisition with the trading or user-administration protocols.

No schema migration or response-field change is needed. Old readers accept the same three-segment media paths and existing rows need no backfill. Old writers still contain the original races: drain old constructor writes/uploads before allowing publication during cutover, and complete the API rollout before treating the draft bound and publication boundary as protected. Rolling back the API also restores those old writer defects, although stored image versions remain readable.

## The preview read

`GET /api/whitelabels/preview/{id}` serves `Draft` and `Active` brands. A suspended brand, like a switched-off one, is `404`: a deactivated white label does not exist for its visitors (ADR 0004). The unguessable identifier is the capability, which is why the response carries no owner, no host and no fallback flag — it is a link handed to whoever built the brand, not proof of operator access. `robots: noindex` is set on the page for the same reason.

## Frontend surfaces

| Surface | Path | Notes |
| --- | --- | --- |
| Constructor | `apps/web/app/(platform)/white-labels/constructor` | Six colour choices, brand fields, live preview, one save button. |
| Brand home | `apps/web/app/white-labels/[brandId]` | **The platform's own home page**, repainted, plus brand copies of register, login, portfolio, leaderboard, markets, events and profiles (ADR 0004). |
| Operator catalog | `apps/admin/src/app/white-labels` | Every brand with status, domain, author and palette swatches. |
| Operator settings | `apps/admin/src/app/white-labels/[id]` | Branding of one brand: name, support email, default language, logo, dark-theme logo, favicon, and both palettes with the header background. |

### Operator settings

Above the form, **Site status** shows whether the brand is on the site and switches it with `disable`/`enable` after a confirmation; the action is disabled for the fallback tenant, and the catalog marks a switched-off brand. The settings form edits branding only; publication status, host and slug are shown read-only. One **Save** writes the brand with `PUT` and then each changed palette with its own `POST .../colorschemes`. These are separate requests, so a failure after the first leaves the earlier part saved; the page keeps the unsaved part in the form and says so. Because `PUT` is a full replacement, the page re-reads the tenant immediately before it and sends the current host and status, so it does not undo a publish or suspend another operator made while the page was open.

An image is uploaded when it is chosen, but only its URL enters the form; it reaches the brand on Save, and **Discard changes** drops it. The header background is the `--header-bg` override in `extraTokens`; every other stored override is carried through a palette save unchanged. A theme the brand lacks can be added from the platform's own palette for that mode. All fourteen tokens are editable, including the semantic colours the constructor withholds, with a note that they must keep their meaning. The preview mirrors `apps/web/lib/white-label-chrome.ts`: the dark theme shows `logoDarkUrl` and falls back to `logoUrl`.

### The brand page is the home page

A brand page must be the real product with different paint — every block, filter, search field and trading control — not a landing page that resembles it. Three things make that structural rather than a promise:

- **`components/home-content.tsx`** holds the entire body of the home page. `app/(platform)/page.tsx` and the brand route both render it, so a block added to the home page appears on every brand without a second edit, and there is no second version to forget. Writing brand-specific markup that duplicates a home block is a defect.
- **The route layouts** own the identity: `app/(platform)/layout.tsx` always renders the platform; `app/white-labels/[id]/layout.tsx` explicitly reads its route ID. `getWhiteLabelPreview`, wrapped in React `cache`, shares that read with the page and its metadata. No path-forwarding proxy or user-supplied request header is needed. The route group changes no public URL.
- **`components/site-frame.tsx`** renders the shared header, page content and footer and puts `paletteStyle` on a full-viewport `.site-document` wrapper. Navigating between the platform and a brand switches layouts; navigating between brands changes the dynamic layout's ID. Route-dependent identity must not live in the persistent root layout or its server template, whose data can survive a client navigation. The root layout keeps the document, language provider, theme initialization and platform metadata; the brand page supplies its own metadata. The wrapper paints the ground around the frame as well as the header, body and footer.

`BrandChrome` swaps exactly three things: the mark, the name and the home link. Navigation, language, wallet and session controls are the same components in the same places. The **theme switch is hidden** on a brand route: a brand ships the palette it designed, so there is nothing for a visitor to switch between. There is likewise **no preview banner** on a brand page — it is the product as its visitors will see it, and an unpublished draft is told apart by its status in the operator catalog. The platform name is also replaced in the copy that names the site (the hero heading `… — prediction markets`, `Now on …`, `Today on …`, the footer copyright) and in the metadata (`og:site_name`, `application-name`, title template) — an `og:site_name` of "Premarex" would advertise the platform on a client's own link.

Nothing else about the brand route is special: an unknown identifier is `notFound()`, and a brand with no palette renders on the platform's colours.

Both web surfaces render the palette as **inline CSS custom properties on a wrapper**, through `paletteStyle` in `apps/web/lib/white-label.ts`. That is deliberate and different from the stylesheet route:

- the constructor preview must repaint on every keystroke, so it cannot wait for a request per change;
- a wrapper scopes the constructor preview, leaving its surrounding platform chrome unchanged; on the brand route the wrapper includes the real header and footer as well as the home content;
- both surfaces go through the same function, so what a person designs in the constructor is exactly what the brand page renders.

Two variables exist only because the platform hardcoded those colours before white label did: `--pulse-accent` (the pulse strip label, painted warning-orange, which is a semantic colour the constructor does not expose) and the `--avatar-from` / `--avatar-to` / `--avatar-ink` trio (the avatar tile is a gradient, not a single token). Both are declared in `globals.css` with the platform's original values, so the platform renders byte-identically, and both are derived from the brand accent for a brand. The gradient ends are fixed light-to-dark rather than theme-relative — deriving the light end from a theme-relative ink inverted it for a light brand.

`apps/web/lib/white-label.ts` therefore keeps its own copy of the token-to-variable mapping, and re-emits every **other** colour variable `globals.css` defines on `:root` as a value derived from the fourteen stored tokens. Leaving one out would keep the platform's value inside brand content — invisible for a dark brand over the dark theme, and unreadable for a light brand seen by a viewer whose theme is dark. `white-label.test.ts` pins both sets and asserts every emitted value is a hex colour.

The constructor groups its palette controls by the part of the site they paint: the header, main area, cards and buttons. Page background, card background, button, button text, body text and border remain stored palette decisions; the header background is a validated `--header-bg` override in `ExtraTokensJson`, so it can differ from the page ground without a schema change. The rest is derived: muted text is pulled toward the background, a hover state toward the ink, and a soft background toward the text. Semantic colours (positive, negative, warning, info) are **not** the constructor's to choose: profit, loss, warning and information must keep their meaning across brands. The theme mode a palette is stored under follows the background's relative luminance, so a person designs one palette rather than filling in a second theme.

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

`Down` drops both tables. No market, order, fill, journal, resolution or settlement row references a white label, so the rollback loses branding an operator entered and nothing economic or auditable. Rolling back `WhiteLabelVisibility` drops only the site switch: every switched-off brand becomes visible again, which an operator must be told before that rollback. During a rolling deploy an old API binary ignores `DisabledAt`, so a brand switched off through a new binary can still be served by an old one until the rollout completes; switch brands off only after it. Once a tenant resolver or a frontend surface depends on these tables, that assessment has to be revisited in this document and in the migration comment together.

## Tests

- `tests/backend/PredictionMarket.Domain.Tests/WhiteLabelBrandingTests.cs` — aggregate invariants, slug/host/colour normalisation, per-mode replacement.
- `tests/backend/PredictionMarket.Infrastructure.Tests/WhiteLabelConfigurationTests.cs` — table names, nullability, filtered unique indexes and check-constraint SQL from the relational model.
- `tests/backend/PredictionMarket.Infrastructure.Tests/PostgresWhiteLabelSchemaTests.cs` — real PostgreSQL: upgrade from `20260814101051_NaturalMarkets` with existing catalog rows, uniqueness, check constraints, fallback handover, cascade delete, the insert/replace behavior of a palette written to an already-saved tenant, and the `WhiteLabelVisibility` upgrade/rollback with rows an older binary wrote. Every test returns without asserting when `ConnectionStrings__Postgres` is absent, so this file is not uniqueness or migration coverage unless a real connection was supplied.
- `tests/backend/PredictionMarket.Api.Tests/WhiteLabelContractTests.cs` — endpoint contract: identity normalisation, conflict codes, status transitions, palette upsert, override rejection at the boundary and at render time, stylesheet content, `ETag`/`304`, the bounded admin catalog, the single admin read, the admin media upload (a content-versioned object per file, brand unchanged), and the site switch (hidden from every public read, idempotent, fallback refused).
- `tests/backend/PredictionMarket.Api.Tests/WhiteLabelConstructorContractTests.cs` — the self-service surface: ownership, the per-author draft bound, slug transliteration, replace-in-place, the second theme, and the preview read.
- `tests/backend/PredictionMarket.Api.Tests/WhiteLabelConcurrencyTests.cs` — real PostgreSQL: publication versus author update in both orders, concurrent draft-limit enforcement and independent owners, concurrent palette insertion, publication during storage I/O, and preservation of legacy/current published image versions. Without `ConnectionStrings__Postgres`, these scenarios are not exercised.
- `tests/backend/PredictionMarket.Api.Tests/AuthenticationBoundaryTests.cs` — every white-label write is refused for an anonymous caller.
- `apps/web/lib/white-label.test.ts` — palette derivation, hex parsing and normalisation, luminance-driven mode and ink, and the full set of emitted CSS variables. It runs only because it is listed in the `test` chain in `apps/web/package.json`; adding a file there is not automatic.
- `apps/web/e2e/white-label.spec.ts` — production Next navigation from brand to platform, back/reload, and the constructor's saved-preview Link to a light brand. Run `npm run build:web`, `npx playwright install chromium`, then `npm run test:e2e --workspace @prediction-market/web`; CI runs this gate after building the frontends.

## Not built yet

- Host-resolver middleware. A brand is reached by identifier, never by the request host, so `Host` is stored and validated but nothing routes on it.
- Publishing from the operator pages. The settings page edits branding only; activation, suspension and the host still go through `PUT /api/admin/whitelabels/{id}` directly.
- Creating a tenant from the operator pages.
- `IsDefault` over HTTP, for the per-row index reason above.
- Retention/collection of unreferenced image versions after abandoned uploads.
- A link to the constructor from the site header. It is reachable by address and from a brand page.

### Brand upload retention

Brand images returned by the media endpoints have immutable content URLs. Staging a new upload starts a 30-day allowance for the editor to save it. Attaching an image as any brand's light logo, dark logo or favicon protects it. Detaching it starts a new 30-day period. The cleanup process rechecks all brand references immediately before retiring a key. An expired upload returns `brand_asset_expired` on attachment and can be uploaded again. The first inventory after upgrade gives older objects of unknown age the same grace period.
