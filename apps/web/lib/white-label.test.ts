import assert from "node:assert/strict";
import { safeAssetUrl, safeBrandAssets } from "../../shared/asset-url";
import {
  brandFieldErrors,
  brandInitials,
  contrastingInk,
  defaultConstructorColors,
  derivedVariableNames,
  lightConstructorColors,
  mixColors,
  modeForColors,
  normalizeHexColor,
  paletteFromConstructor,
  paletteStyle,
  paletteVariables,
  parseHexColor,
  relativeLuminance,
  type WhiteLabelPalette,
} from "./white-label";

// Every stored token reaches a CSS variable. A token added to the API without a variable here would silently
// stop being previewable, which is the whole point of the constructor.
const palette = paletteFromConstructor(defaultConstructorColors);
assert.equal(Object.keys(paletteVariables).length, 14);
assert.equal(Object.keys(palette).length, 14);
assert.deepEqual(Object.keys(palette).sort(), Object.keys(paletteVariables).sort());
const style = paletteStyle(palette) as unknown as Record<string, string>;
assert.equal(style["--bg"], "#080b0d");
assert.equal(style["--lime"], "#c9ff65");
assert.equal(style["--on-accent"], "#0a1005");

// A header can be distinct from the page ground. Overrides are applied to both the live preview and the brand page,
// while malformed values stay out of the inline style even if an unexpected response somehow reaches the client.
const headerStyle = paletteStyle(palette, { "--header-bg": "#123456", "--unsafe": "url(https://attacker.test)" }) as unknown as Record<string, string>;
assert.equal(headerStyle["--header-bg"], "#123456");
assert.equal(headerStyle["--unsafe"], undefined);

// A brand palette is applied to a wrapper, not to :root, so every colour variable globals.css defines must be
// re-emitted here. One left out would keep the platform's value inside brand content — invisible for a dark brand
// over the dark theme, and unreadable for a light brand seen by a viewer whose theme is dark.
for (const variable of Object.values(paletteVariables)) assert.ok(variable in style, `${variable} is not emitted`);
for (const variable of derivedVariableNames()) assert.ok(variable in style, `${variable} is not emitted`);
assert.equal(Object.keys(style).length, Object.keys(paletteVariables).length + derivedVariableNames().length);
for (const [variable, value] of Object.entries(style)) {
  assert.match(value, /^#[0-9a-f]{6}$/, `${variable} is not a hex colour`);
}

// Variables the platform hardcoded before white label existed, and that a brand must therefore own: the pulse
// strip's label (the platform paints it warning-orange) and the avatar gradient (three values, not one token).
assert.equal(style["--pulse-accent"], palette.accent);
assert.notEqual(style["--pulse-accent"], "#ffb86b");
assert.equal(style["--avatar-ink"], palette.accentContrast);
const lightStyle = paletteStyle(paletteFromConstructor(lightConstructorColors)) as unknown as Record<string, string>;
assert.equal(lightStyle["--avatar-ink"], lightConstructorColors.accentContrast);
// The gradient runs light to dark on every palette. Deriving the light end from a theme-relative ink inverted it
// for a light brand, which read as a flat, slightly backwards tile.
for (const emitted of [style, lightStyle]) {
  assert.ok(
    relativeLuminance(emitted["--avatar-from"]) > relativeLuminance(emitted["--avatar-to"]),
    "the avatar gradient must run light to dark",
  );
}

// Accent-as-text has to earn its contrast: a light brand darkens it, a dark brand can use the accent directly.
assert.equal(style["--lime-text"], palette.accent);
assert.notEqual(lightStyle["--lime-text"], lightConstructorColors.accent);
assert.ok(relativeLuminance(lightStyle["--lime-text"]) < relativeLuminance(lightConstructorColors.accent));

// Shorthand and upper case are accepted on the way in and normalised to the only shape the API stores.
assert.deepEqual(parseHexColor("#ABC"), { r: 170, g: 187, b: 204 });
assert.equal(normalizeHexColor("  #ABC "), "#aabbcc");
assert.equal(normalizeHexColor("#C9FF65"), "#c9ff65");
assert.equal(normalizeHexColor("c9ff65"), null);
assert.equal(normalizeHexColor("#c9ff6"), null);
assert.equal(normalizeHexColor("red"), null);
assert.equal(parseHexColor(""), null);

// Mixing is clamped and symmetric at the ends, so a derived token can never leave the hex range.
assert.equal(mixColors("#000000", "#ffffff", 0), "#000000");
assert.equal(mixColors("#000000", "#ffffff", 1), "#ffffff");
assert.equal(mixColors("#000000", "#ffffff", 0.5), "#808080");
assert.equal(mixColors("#000000", "#ffffff", 5), "#ffffff");
assert.equal(mixColors("#000000", "#ffffff", -3), "#000000");
assert.equal(mixColors("nonsense", "#ffffff", 0.5), "#080b0d");

// Luminance drives both the readable ink and the theme mode a palette is stored under.
assert.ok(relativeLuminance("#ffffff") > 0.9);
assert.ok(relativeLuminance("#000000") < 0.01);
assert.equal(contrastingInk("#ffffff"), "#101410");
assert.equal(contrastingInk("#080b0d"), "#f7faf3");
assert.equal(modeForColors(defaultConstructorColors), "Dark");
assert.equal(modeForColors(lightConstructorColors), "Light");

// The six chosen colours survive expansion untouched; the rest are derived from them.
assert.equal(palette.background, defaultConstructorColors.background);
assert.equal(palette.surface, defaultConstructorColors.surface);
assert.equal(palette.accent, defaultConstructorColors.accent);
assert.equal(palette.accentContrast, defaultConstructorColors.accentContrast);
assert.equal(palette.textPrimary, defaultConstructorColors.textPrimary);
assert.equal(palette.border, defaultConstructorColors.border);
assert.notEqual(palette.backgroundSoft, palette.background);
assert.notEqual(palette.textMuted, palette.textPrimary);
assert.notEqual(palette.accentHover, palette.accent);

// A dark palette lightens its hover state and a light one darkens it, so the accent stays distinguishable.
assert.ok(relativeLuminance(palette.accentHover) > relativeLuminance(palette.accent));
const lightPalette = paletteFromConstructor(lightConstructorColors);
assert.ok(relativeLuminance(lightPalette.accentHover) < relativeLuminance(lightPalette.accent));

// Semantic colours are not the constructor's to choose: profit, loss, warning and information keep their meaning.
assert.equal(palette.positive, lightPalette.positive);
assert.equal(palette.negative, lightPalette.negative);
assert.equal(palette.warning, lightPalette.warning);
assert.equal(palette.info, lightPalette.info);

// An invalid colour falls back instead of producing a value the API would reject.
const broken = paletteFromConstructor({ ...defaultConstructorColors, accent: "not a colour" });
assert.equal(broken.accent, defaultConstructorColors.accent);
for (const value of Object.values(broken as unknown as WhiteLabelPalette)) {
  assert.match(value, /^#[0-9a-f]{6}$/);
}

// Brand validation mirrors the aggregate so a person is told before a request is spent.
assert.deepEqual(brandFieldErrors({ name: "  ", logoUrl: "", faviconUrl: "", supportEmail: "" }), { name: "required" });
assert.deepEqual(brandFieldErrors({ name: "x".repeat(121), logoUrl: "", faviconUrl: "", supportEmail: "" }), { name: "tooLong" });
assert.deepEqual(brandFieldErrors({ name: "Мой бренд", logoUrl: "", faviconUrl: "", supportEmail: "nope" }), { supportEmail: "invalid" });
assert.deepEqual(brandFieldErrors({ name: "Мой бренд", logoUrl: "", faviconUrl: "", supportEmail: " ops@example.test " }), {});
assert.deepEqual(brandFieldErrors({ name: "Brand", logoUrl: `https://x.test/${"a".repeat(2048)}`, faviconUrl: "", supportEmail: "" }), { logoUrl: "tooLong" });

for (const asset of ["/logo.svg", "/api/media/white-labels/photo.webp?v=2", "https://images.example.test/logo"]) {
  assert.equal(safeAssetUrl(asset), asset);
}
for (const asset of ["/logo", "/preview/../logo.png", "/api/private/icon.png", "http://images.example.test/logo.png",
  "ftp://archive.example.test/logo.png", "//images.example.test/x.png", "/%70review.png", "https://user@images.example.test/logo"]) {
  assert.equal(safeAssetUrl(asset), null);
}
assert.deepEqual(safeBrandAssets({ logoUrl: "/logo.svg", logoDarkUrl: "/legacy", faviconUrl: null }), { logoUrl: "/logo.svg", logoDarkUrl: null, faviconUrl: null });

assert.equal(brandInitials("Мой Бренд"), "МБ");
assert.equal(brandInitials("Solaris"), "SO");
assert.equal(brandInitials("   "), "WL");

console.log("white label tests passed");
