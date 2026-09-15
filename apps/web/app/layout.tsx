import type { Metadata } from "next";
import { headers } from "next/headers";
import { I18nProvider } from "@/components/i18n-provider";
import { SiteFooter } from "@/components/site-footer";
import { SiteHeader } from "@/components/site-header";
import { brandName } from "@/lib/brand";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";
import { getServerTheme } from "@/lib/server-theme";
import { resolveSiteUrl } from "@/lib/site-url";
import { publicOrigin } from "@/lib/seo";
import { themeInitScript } from "@/lib/theme";
import { paletteStyle } from "@/lib/white-label";
import { brandChromeOf, resolveRequestBrand, selectBrandScheme } from "@/lib/white-label-request";
import "./globals.css";

export async function generateMetadata(): Promise<Metadata> {
  const locale = await getServerLocale();
  const headerStore = await headers();
  const siteUrl = resolveSiteUrl({
    configured: process.env.NEXT_PUBLIC_SITE_URL,
    forwardedHost: headerStore.get("x-forwarded-host"),
    forwardedProto: headerStore.get("x-forwarded-proto"),
    host: headerStore.get("host"),
  });
  // On a brand route the site is that brand, so the platform name must not survive in the metadata either: an
  // `og:site_name` or `application-name` of "Premarex" would advertise the platform on a client's own link.
  const brand = await resolveRequestBrand();
  if (brand) {
    return {
      metadataBase: siteUrl,
      title: { default: brand.name, template: `%s · ${brand.name}` },
      applicationName: brand.name,
      robots: { index: false, follow: false },
      openGraph: {
        type: "website",
        locale: locale === "en" ? "en_US" : "ru_RU",
        siteName: brand.name,
        title: brand.name,
      },
      twitter: { card: "summary", title: brand.name },
      ...(brand.faviconUrl ? { icons: { icon: brand.faviconUrl } } : {}),
    };
  }

  const title = pick(locale, `${brandName} — автоматические рынки прогнозов`, `${brandName} — automatic prediction markets`);
  const description = pick(locale,
    `${brandName} — автоматические рынки криптовалют, Forex, CFD, экономических релизов и природных событий на виртуальный баланс VUSD без денежной стоимости.`,
    `${brandName} offers automatic cryptocurrency, Forex, CFD, economic-release, and natural-event markets using a virtual VUSD balance with no cash value.`);
  const socialDescription = pick(locale,
    "Криптовалюты, Forex, CFD, экономические релизы и природные события с открытой книгой заявок и проверяемым источником результата.",
    "Cryptocurrency, Forex, CFD, economic-release, and natural-event markets with an open order book and a verifiable outcome source.");
  return {
    metadataBase: new URL(publicOrigin),
    title: { default: title, template: `%s · ${brandName}` },
    description,
    applicationName: brandName,
    icons: {
      icon: [
        { url: "/favicon.svg", type: "image/svg+xml" },
        { url: "/favicon.ico" },
      ],
      apple: "/apple-touch-icon.png",
    },
    openGraph: {
      type: "website",
      locale: locale === "en" ? "en_US" : "ru_RU",
      siteName: brandName,
      title,
      description: socialDescription,
      images: [{ url: "/premarex-social-preview.png", width: 1200, height: 630, alt: title }],
    },
    twitter: {
      card: "summary_large_image",
      title,
      description: pick(locale,
        "Автоматические рынки криптовалют, Forex, CFD, экономических релизов и природных событий. VUSD не имеет денежной стоимости.",
        "Automatic cryptocurrency, Forex, CFD, economic-release, and natural-event markets. VUSD has no cash value."),
      images: ["/premarex-social-preview.png"],
    },
  };
}

export default async function RootLayout({ children }: Readonly<{ children: React.ReactNode }>) {
  const locale = await getServerLocale();
  const theme = await getServerTheme();
  // A brand page is this same document repainted, so the palette and the chrome are resolved here, above the page:
  // the header and footer live in this layout, and a nested layout cannot reach them.
  const brand = await resolveRequestBrand();
  const scheme = brand ? selectBrandScheme(brand, theme) : null;
  const isLight = scheme ? scheme.mode === "Light" : theme === "light";
  const brandChrome = brand ? brandChromeOf(brand, isLight) : null;
  return (
    <html lang={locale} data-theme={theme} style={{ colorScheme: theme }} suppressHydrationWarning>
      <head>
        <script dangerouslySetInnerHTML={{ __html: themeInitScript }} />
      </head>
      {/* The palette goes on the body so it also covers the ground behind the frame, not only the frame itself. */}
      <body style={scheme ? paletteStyle(scheme.palette, scheme.extraTokens) : undefined} data-brand={brand?.slug}>
        <I18nProvider locale={locale}>
          <a className="skip-link" href="#main-content">{pick(locale, "Перейти к содержанию", "Skip to content")}</a>
          <div className="app-frame">
            <SiteHeader theme={theme} brand={brandChrome} />
            <main id="main-content">{children}</main>
            <SiteFooter brand={brandChrome} />
          </div>
        </I18nProvider>
      </body>
    </html>
  );
}
