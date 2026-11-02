# Public UI presentation

The public site keeps the Premarex logo, graphite/light palettes, existing font stack and lime accent. White-label pages use the same components and their own palette variables. This presentation pass changes no HTTP fields, money units, market lifecycle predicates, trading calculations or authentication flows.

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

Onboarding remains before market discovery and preserves the frozen-opening-price comparison, price protection, full/partial/zero execution, the distinction between an order and a trade, winning-contract payout, and fee disclosure. Its shorter copy is bilingual. Login no longer adds a welcome kicker above the form title; all virtual-balance consent and OAuth disclosures remain.

`apps/web/e2e/public-ui.spec.ts` runs through the existing Playwright/CI command. It checks explanation size and panel/document overflow at 320, 390 and 1440 pixels in RU/EN and dark/light, including the platform home, an active market, login and a white-label home. It also checks keyboard entry and mobile search/reset. Existing fee and white-label browser scenarios remain required.

The design review follows [Unslop](https://github.com/heydamir/unslop) by Damir Sokolovsky ([@heydamir](https://x.com/heydamir)), CC BY 4.0. Its visual direction was approved before implementation. Screenshots of the original and updated UI are kept as local review artifacts; their mock prices and timestamps may differ because the market data is time-dependent.
