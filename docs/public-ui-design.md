# Public UI presentation

The public site keeps the Premarex logo, graphite/light palettes, existing font stack and lime accent. White-label pages use the same components and their own palette variables.

## Readability and hierarchy

- Rendered explanatory text and metadata are at least 12 CSS pixels. Onboarding, contract explanations, VUSD consent and trading guidance use 13–14 pixels where space permits; important financial details remain visible on narrow screens.
- Interface weights use 400, 500 and 600. Ordinary metadata uses sentence case and normal tracking. Symbols such as BTC/USDT and language abbreviations retain their authored casing.
- Numbers use tabular figures. Yes/No actions align consistently, and card footers allow the trading deadline to wrap rather than hiding it. Mobile cards retain the participant count.
- Related spacing follows a 4-pixel rhythm, with small optical adjustments inside controls. Buttons share consistent heights; mobile outcome actions are at least 44 pixels tall.

## Color and interaction

- Plain surfaces and hairline borders carry the interface. Decorative background washes, colored shadows, avatar gradients, orbit decorations and card movement on hover are removed.
- Lime marks the primary action and meaningful market values. Semantic outcome, error and data-series colors keep their meanings. The real chart remains the main visual on a market page.
- Axis labels and input placeholders use readable muted colors in both platform themes. Brand palette variables remain authoritative for white-label presentation.
- Lucide icons share a 1.5-pixel stroke; related utility icons use 16 pixels and auth feature icons use 18 pixels.
- Feedback transitions name their properties and share one easing curve. Loading spinners remain tied to pending work; reduced-motion overrides remain in place. Keyboard focus rings and the skip link stay visible.

## Content and verification

Discovery applies search, category filters and volume sorting to every Open or Scheduled market returned by the catalog. The first 100 matching cards appear immediately. Show more displays the next 100. The chance indicator displays the market estimate. A Buy link quotes the API’s best ask in atoms, including a complementary participant bid. An empty book offers a limit order on the selected outcome. A closed window offers a view link. Market details open in Limit mode when the selected outcome has no offers.

Market sign-in and registration carry the selected outcome through password or Google authentication. The return path must identify a market on the originating white label or platform. Unrecognized destinations lead to the corresponding portfolio. A participant can recover their submitted order receipt after suspension or the betting cutoff using the original wallet and command ID.

The portfolio loads recent order history and every active remainder independently. A fill or cancellation refreshes the balance and order rows while preserving the selected tab and any profile draft. A participant can change the password from the portfolio using the current password. The demo never submits credentials.

The ticket keeps the participant’s typed price or quantity while editing. At submission it converts the price to integer atoms and checks the configured tick. A limit sale displays gross proceeds and fees at the same limit price. The available-balance check for a buy uses the maximum reserve. A self-trade prevention result is visible even when another part of the order filled.

The trading clock uses the server snapshot for hydration and checks opening, cut-off, early ending and lifecycle status. Market lifecycle notifications refresh the ticket even while trading is suspended. Wallet updates use the authenticated participant’s private subscription. Market, wallet and reference-price connections carry the current white-label selector through negotiation and WebSocket reconnects. Order book and history reads use the same scope. Reference charts discard responses for previous ranges.

The active white label owns its links, legacy market redirects, page titles, social previews and return link from a missing market. Canonical URLs use the configured site origin. Stored brand images must match the permitted media URL format. An unavailable logo uses the brand initials, and an unavailable favicon uses the site's default. Economic release rules show the published cut-off, and natural market rules retain the published precision of magnitude thresholds.

Onboarding remains before market discovery and preserves the frozen-opening-price comparison, price protection, full/partial/zero execution, the distinction between an order and a trade, winning-contract payout, and fee disclosure. Its shorter copy is bilingual. Login no longer adds a welcome kicker above the form title; all virtual-balance consent and OAuth disclosures remain.

`apps/web/e2e/public-ui.spec.ts` runs through the existing Playwright/CI command. It checks explanation size and panel/document overflow at 320, 390 and 1440 pixels in RU/EN and dark/light, including the platform home, an active market, login and a white-label home. It also checks keyboard entry and mobile search/reset. Existing fee and white-label browser scenarios remain required.

The design review follows [Unslop](https://github.com/heydamir/unslop) by Damir Sokolovsky ([@heydamir](https://x.com/heydamir)), CC BY 4.0. Its visual direction was approved before implementation. Screenshots of the original and updated UI are kept as local review artifacts; their mock prices and timestamps may differ because the market data is time-dependent.
