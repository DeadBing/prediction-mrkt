import { isLiveApiConfigured } from "@/lib/api";
import { SiteFooter } from "@/components/site-footer";
import { SiteHeader } from "@/components/site-header";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";
import { getServerTheme } from "@/lib/server-theme";
import { paletteStyle } from "@/lib/white-label";
import { brandChromeOf, selectBrandScheme } from "@/lib/white-label-request";
import type { WhiteLabelPreview } from "@/lib/types";

// Each route layout owns its frame: the platform is always unbranded, and the brand layout is keyed by its ID.
export async function SiteFrame({ children, brand = null }: Readonly<{ children: React.ReactNode; brand?: WhiteLabelPreview | null }>) {
  const locale = await getServerLocale();
  const theme = await getServerTheme();
  const scheme = brand ? selectBrandScheme(brand, theme) : null;
  const chrome = brand ? brandChromeOf(brand, scheme ? scheme.mode === "Light" : theme === "light") : null;
  return (
    <div className="site-document" style={scheme ? paletteStyle(scheme.palette, scheme.extraTokens) : undefined} data-brand={brand?.slug}>
      <a className="skip-link" href="#main-content">{pick(locale, "Перейти к содержанию", "Skip to content")}</a>
      <div className="app-frame">
        <SiteHeader key={brand?.id ?? "platform"} theme={theme} brand={chrome} liveMode={isLiveApiConfigured} />
        <main id="main-content">{children}</main>
        <SiteFooter brand={chrome} />
      </div>
    </div>
  );
}
