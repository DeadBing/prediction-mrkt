import type { CSSProperties } from "react";

/**
 * The palette the API stores, in the same order as `ColorPalette.TokenNames` on the backend.
 */
export interface WhiteLabelPalette {
  background: string;
  backgroundSoft: string;
  surface: string;
  surfaceRaised: string;
  border: string;
  textPrimary: string;
  textMuted: string;
  accent: string;
  accentHover: string;
  accentContrast: string;
  positive: string;
  negative: string;
  warning: string;
  info: string;
}

export type WhiteLabelMode = "Dark" | "Light";

/**
 * Token to CSS custom property. This mirrors `WhiteLabelEndpoints.CssTokens` and the table in
 * `docs/white-label-contract.md`; the constructor keeps its own copy because a live preview cannot wait for a
 * request per keystroke. Changing one side without the other is a defect, and `white-label.test.ts` asserts that
 * every palette token is mapped.
 */
export const paletteVariables: Record<keyof WhiteLabelPalette, string> = {
  background: "--bg",
  backgroundSoft: "--bg-soft",
  surface: "--panel",
  surfaceRaised: "--panel-raised",
  border: "--line",
  textPrimary: "--text",
  textMuted: "--muted",
  accent: "--lime",
  accentHover: "--lime-hover",
  accentContrast: "--on-accent",
  positive: "--success-copy",
  negative: "--red",
  warning: "--orange",
  info: "--cyan",
};

/**
 * What the constructor actually asks a person to choose. Everything else in the palette is derived from these, so
 * the form stays a handful of decisions instead of fourteen.
 */
export const constructorTokens = [
  "background",
  "surface",
  "accent",
  "accentContrast",
  "textPrimary",
  "border",
] as const;

export type ConstructorToken = (typeof constructorTokens)[number];
export type ConstructorColors = Record<ConstructorToken, string>;

/** The platform's own dark palette, so an untouched constructor starts from something coherent. */
export const defaultConstructorColors: ConstructorColors = {
  background: "#080b0d",
  surface: "#111619",
  accent: "#c9ff65",
  accentContrast: "#0a1005",
  textPrimary: "#f1f4ed",
  border: "#263036",
};

export const lightConstructorColors: ConstructorColors = {
  background: "#f3f5f0",
  surface: "#ffffff",
  accent: "#3f6a12",
  accentContrast: "#ffffff",
  textPrimary: "#141a16",
  border: "#d3d9d0",
};

/**
 * Header paint is an override rather than another stored palette column. A header can be a distinct band without
 * changing the page ground, and `ExtraTokensJson` is the contract-approved home for that long-tail presentation
 * choice.
 */
export const headerBackgroundToken = "--header-bg";

export type ConstructorExtraTokens = Record<typeof headerBackgroundToken, string>;

export const defaultConstructorExtraTokens: ConstructorExtraTokens = {
  [headerBackgroundToken]: "#080b0d",
};

export const lightConstructorExtraTokens: ConstructorExtraTokens = {
  [headerBackgroundToken]: "#f3f5f0",
};

/** Semantic colours the constructor does not expose: profit, loss, warning and information keep their meaning. */
const semanticColors = {
  positive: "#bbd78e",
  negative: "#ff7474",
  warning: "#ffb86b",
  info: "#6ee7ff",
} as const;

interface Rgb {
  r: number;
  g: number;
  b: number;
}

/** Accepts `#rgb` and `#rrggbb` in any case. Returns null rather than throwing: this parses live form input. */
export function parseHexColor(value: string): Rgb | null {
  const text = value?.trim().toLowerCase() ?? "";
  if (!/^#([0-9a-f]{3}|[0-9a-f]{6})$/.test(text)) return null;
  const digits = text.length === 4
    ? [text[1], text[1], text[2], text[2], text[3], text[3]].join("")
    : text.slice(1);
  return {
    r: Number.parseInt(digits.slice(0, 2), 16),
    g: Number.parseInt(digits.slice(2, 4), 16),
    b: Number.parseInt(digits.slice(4, 6), 16),
  };
}

/** Normalises to lowercase `#rrggbb`, the only shape the API stores. */
export function normalizeHexColor(value: string): string | null {
  const rgb = parseHexColor(value);
  return rgb ? formatHexColor(rgb) : null;
}

function formatHexColor({ r, g, b }: Rgb): string {
  const channel = (value: number) => Math.max(0, Math.min(255, Math.round(value))).toString(16).padStart(2, "0");
  return `#${channel(r)}${channel(g)}${channel(b)}`;
}

/**
 * Blends `weight` of `toward` into `color`. Used to derive the palette tokens the constructor hides, so a chosen
 * background produces a matching soft background rather than a hardcoded one.
 */
export function mixColors(color: string, toward: string, weight: number): string {
  const from = parseHexColor(color);
  const to = parseHexColor(toward);
  if (!from || !to) return normalizeHexColor(color) ?? defaultConstructorColors.background;
  const ratio = Math.max(0, Math.min(1, weight));
  return formatHexColor({
    r: from.r + (to.r - from.r) * ratio,
    g: from.g + (to.g - from.g) * ratio,
    b: from.b + (to.b - from.b) * ratio,
  });
}

/** Perceived brightness on the WCAG relative-luminance curve, 0 for black and 1 for white. */
export function relativeLuminance(color: string): number {
  const rgb = parseHexColor(color);
  if (!rgb) return 0;
  const channel = (value: number) => {
    const normalized = value / 255;
    return normalized <= 0.03928 ? normalized / 12.92 : ((normalized + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * channel(rgb.r) + 0.7152 * channel(rgb.g) + 0.0722 * channel(rgb.b);
}

/** The ink that stays readable on a background, used as the starting value for button text. */
export function contrastingInk(background: string): string {
  return relativeLuminance(background) > 0.45 ? "#101410" : "#f7faf3";
}

/**
 * Which theme mode a palette belongs to. The constructor designs one palette, and its background decides where it
 * is stored, so a person never has to fill in a second theme they did not ask for.
 */
export function modeForColors(colors: ConstructorColors): WhiteLabelMode {
  return relativeLuminance(colors.background) > 0.45 ? "Light" : "Dark";
}

/**
 * Expands the six chosen colours into the stored palette. Derivation is deliberate: a muted text colour pulled
 * toward the background, and a hover state pulled toward the ink, stay legible for any accent a person picks.
 */
export function paletteFromConstructor(colors: ConstructorColors): WhiteLabelPalette {
  const background = normalizeHexColor(colors.background) ?? defaultConstructorColors.background;
  const surface = normalizeHexColor(colors.surface) ?? defaultConstructorColors.surface;
  const accent = normalizeHexColor(colors.accent) ?? defaultConstructorColors.accent;
  const accentContrast = normalizeHexColor(colors.accentContrast) ?? contrastingInk(accent);
  const textPrimary = normalizeHexColor(colors.textPrimary) ?? defaultConstructorColors.textPrimary;
  const border = normalizeHexColor(colors.border) ?? defaultConstructorColors.border;
  const isLight = relativeLuminance(background) > 0.45;

  return {
    background,
    backgroundSoft: mixColors(background, textPrimary, 0.06),
    surface,
    surfaceRaised: mixColors(surface, textPrimary, 0.05),
    border,
    textPrimary,
    textMuted: mixColors(textPrimary, background, 0.45),
    accent,
    accentHover: mixColors(accent, isLight ? "#000000" : "#ffffff", 0.16),
    accentContrast,
    ...semanticColors,
  };
}

/**
 * The variables `globals.css` defines on `:root` that the stored palette does not name directly. A brand palette is
 * applied to a wrapper, not to `:root`, so anything left out here would keep the platform's own value inside brand
 * content — harmless for a dark brand over the dark theme, and unreadable for a light brand seen by a viewer whose
 * theme is dark. They are derived from the fourteen stored tokens rather than stored, so an operator still chooses
 * six colours instead of forty.
 */
function derivedVariables(palette: WhiteLabelPalette): Record<string, string> {
  const isLight = relativeLuminance(palette.background) > 0.45;
  const ink = isLight ? "#000000" : "#ffffff";
  return {
    "--panel-hover": mixColors(palette.surface, palette.textPrimary, 0.06),
    "--line-soft": mixColors(palette.border, palette.background, 0.5),
    "--line-hover": mixColors(palette.border, palette.textPrimary, 0.25),
    "--muted-bright": mixColors(palette.textMuted, palette.textPrimary, 0.5),
    "--lime-dark": mixColors(palette.accent, "#000000", 0.3),
    // Accent-as-text needs contrast against the background, which a light brand's accent rarely has on its own.
    "--lime-text": isLight ? mixColors(palette.accent, "#000000", 0.35) : palette.accent,
    "--danger-copy": mixColors(palette.negative, ink, isLight ? 0.25 : 0.35),
    "--header-bg": palette.background,
    "--header-line": palette.border,
    "--footer-bg": palette.backgroundSoft,
    "--pulse-bg": mixColors(palette.background, palette.surface, 0.5),
    "--inset": mixColors(palette.background, palette.surface, 0.35),
    "--inset-alt": mixColors(palette.background, palette.surface, 0.2),
    "--chart-well": mixColors(palette.background, palette.surface, 0.35),
    "--chart-grid": palette.border,
    "--chart-axis": palette.textMuted,
    "--chart-tooltip-bg": palette.surfaceRaised,
    "--chart-tooltip-border": mixColors(palette.border, palette.textPrimary, 0.2),
    "--surface-mute": mixColors(palette.background, palette.textPrimary, 0.03),
    "--surface-mute-hover": mixColors(palette.background, palette.textPrimary, 0.06),
    "--track": palette.border,
    "--auth-scene-bg": mixColors(palette.background, palette.accent, 0.06),
    "--placeholder": palette.textMuted,
    "--table-head": palette.textMuted,
    "--toast-bg": mixColors(palette.surface, palette.accent, 0.05),
    // The pulse strip's own label colour. The platform paints it warning-orange, which is a semantic colour the
    // constructor does not expose, so a brand would otherwise keep the platform's yellow on its own home page.
    "--pulse-accent": isLight ? mixColors(palette.accent, "#000000", 0.35) : palette.accent,
    // The avatar tile is a gradient, not a single token, so it needs its own ends rather than reading --lime. The
    // ends are fixed light-to-dark, not theme-relative: a light palette would otherwise invert the gradient.
    "--avatar-from": mixColors(palette.accent, "#ffffff", 0.35),
    "--avatar-to": mixColors(palette.accent, "#000000", 0.25),
    "--avatar-ink": palette.accentContrast,
  };
}

/**
 * The palette as inline custom properties for a wrapper element. The constructor preview and the brand page both
 * render through this, so what a person designs is exactly what the brand page shows.
 */
export function paletteStyle(palette: WhiteLabelPalette, extraTokens?: Record<string, string> | null): CSSProperties {
  const style: Record<string, string> = {};
  for (const [token, variable] of Object.entries(paletteVariables)) {
    style[variable] = palette[token as keyof WhiteLabelPalette];
  }
  // Values passed here were accepted by the API's colour-literal validation. Keep the defensive check as this helper
  // is also used by the live preview, where a malformed value must not become an arbitrary inline CSS declaration.
  const safeExtraTokens = Object.fromEntries(
    Object.entries(extraTokens ?? {}).filter(([name, value]) =>
      /^--[a-z0-9][a-z0-9-]{0,61}$/.test(name)
      && /^(?:#[0-9a-f]{3}|#[0-9a-f]{4}|#[0-9a-f]{6}|#[0-9a-f]{8}|rgba?\([0-9 ,.\/%]+\))$/i.test(value.trim()),
    ),
  );
  return { ...style, ...derivedVariables(palette), ...safeExtraTokens } as CSSProperties;
}

/** The variable names `paletteStyle` emits beyond the stored palette, exposed so the test can pin the set. */
export function derivedVariableNames(): string[] {
  return Object.keys(derivedVariables(paletteFromConstructor(defaultConstructorColors)));
}

/** Reads a stored palette back into the six constructor fields, so an existing brand can be reopened. */
export function constructorColorsFromPalette(palette: WhiteLabelPalette): ConstructorColors {
  return {
    background: palette.background,
    surface: palette.surface,
    accent: palette.accent,
    accentContrast: palette.accentContrast,
    textPrimary: palette.textPrimary,
    border: palette.border,
  };
}

export interface BrandFields {
  name: string;
  logoUrl: string;
  faviconUrl: string;
  supportEmail: string;
}

export const emptyBrandFields: BrandFields = { name: "", logoUrl: "", faviconUrl: "", supportEmail: "" };

/**
 * Client-side validation that mirrors the aggregate's rules, so a person is told what is wrong before a request is
 * spent. The server still rejects independently; this is a courtesy, not the guard.
 */
export function brandFieldErrors(fields: BrandFields): Partial<Record<keyof BrandFields, "required" | "tooLong" | "invalid">> {
  const errors: Partial<Record<keyof BrandFields, "required" | "tooLong" | "invalid">> = {};
  const name = fields.name.trim();
  if (!name) errors.name = "required";
  else if (name.length > 120) errors.name = "tooLong";
  if (fields.logoUrl.trim().length > 2048) errors.logoUrl = "tooLong";
  if (fields.faviconUrl.trim().length > 2048) errors.faviconUrl = "tooLong";
  const email = fields.supportEmail.trim();
  if (email && (!email.includes("@") || email.length > 320)) errors.supportEmail = "invalid";
  return errors;
}

// Re-exported rather than defined twice: the header, the footer and the constructor preview must all fall back to
// the same initials, and two copies would eventually disagree.
export { brandInitials } from "./white-label-chrome";
