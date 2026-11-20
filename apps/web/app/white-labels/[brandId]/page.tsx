import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { headers } from "next/headers";
import { HomeContent } from "@/components/home-content";
import { isLiveApiConfigured, predictionMarketApi } from "@/lib/api";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";
import { getHomePresentationHints } from "@/lib/server-home-hints";
import { resolveSiteUrl } from "@/lib/site-url";
import { getWhiteLabelPreview } from "@/lib/white-label-request";

export const dynamic = "force-dynamic";

export async function generateMetadata({ params }: { params: Promise<{ brandId: string }> }): Promise<Metadata> {
  const { brandId: id } = await params;
  const locale = await getServerLocale();
  const brand = await getWhiteLabelPreview(id);
  if (!brand) {
    return { title: pick(locale, "Бренд не найден", "Brand not found"), robots: { index: false, follow: false } };
  }

  const headerStore = await headers();
  return {
    metadataBase: resolveSiteUrl({
      configured: process.env.NEXT_PUBLIC_SITE_URL,
      forwardedHost: headerStore.get("x-forwarded-host"),
      forwardedProto: headerStore.get("x-forwarded-proto"),
      host: headerStore.get("host"),
    }),
    title: { absolute: brand.name },
    applicationName: brand.name,
    openGraph: {
      type: "website",
      locale: locale === "en" ? "en_US" : "ru_RU",
      siteName: brand.name,
      title: brand.name,
    },
    twitter: { card: "summary", title: brand.name, images: [] },
    description: pick(locale,
      `Главная страница бренда ${brand.name}: те же рынки и функции, свои цвета и логотип.`,
      `The ${brand.name} home page: the same markets and features, its own colours and logo.`),
    // The identifier is a preview capability, and a draft is not published copy. Neither belongs in a search index.
    robots: { index: false, follow: false },
    ...(brand.faviconUrl ? { icons: { icon: brand.faviconUrl } } : {}),
  };
}

/**
 * The brand's home page. It renders the platform's own home content, so every block, filter, search field and
 * trading button is the real thing rather than a lookalike; the palette, the logo and the site name are swapped by
 * the brand layout for this route. Anything added to the home page appears here without a second edit.
 *
 * A missing brand is 404: the address promised a brand, and an unknown identifier has none to repaint. There is no
 * preview banner: a brand page is the product as its visitors will see it, and an unpublished draft is told apart
 * by its status in the operator catalog, not by a notice on the brand's own home page.
 */
export default async function WhiteLabelHomePage({ params }: { params: Promise<{ brandId: string }> }) {
  const { brandId: id } = await params;
  const locale = await getServerLocale();
  const brand = await getWhiteLabelPreview(id);
  if (!brand) notFound();

  const [data, hints] = await Promise.all([predictionMarketApi.getHome(), getHomePresentationHints()]);

  return <HomeContent data={data} locale={locale} brandName={brand.name} hints={hints} liveMode={isLiveApiConfigured} />;
}
