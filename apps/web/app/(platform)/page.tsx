import { HomeContent } from "@/components/home-content";
import { isLiveApiConfigured, predictionMarketApi } from "@/lib/api";
import { brandName } from "@/lib/brand";
import { getServerLocale } from "@/lib/server-locale";
import { jsonLd, pageMetadata, websiteSchema } from "@/lib/seo";
import { pick } from "@/lib/locale";
import { getHomePresentationHints } from "@/lib/server-home-hints";

export async function generateMetadata() {
  const locale = await getServerLocale();
  return pageMetadata("/", pick(locale, "Premarex — рынки прогнозов на события", "Premarex — event prediction markets"),
    pick(locale, "Прогнозы на криптовалюты, Forex, экономические и природные события. Торгуйте контрактами на виртуальный VUSD без денежной стоимости.",
      "Cryptocurrency, Forex, economic and natural-event predictions. Trade contracts using virtual VUSD with no cash value."), locale);
}

export const dynamic = "force-dynamic";

export default async function HomePage() {
  const locale = await getServerLocale();
  const [data, hints] = await Promise.all([predictionMarketApi.getHome(), getHomePresentationHints()]);

  return <>
    <script type="application/ld+json" dangerouslySetInnerHTML={{ __html: jsonLd(websiteSchema(locale)) }} />
    <HomeContent data={data} locale={locale} brandName={brandName} hints={hints} liveMode={isLiveApiConfigured} />
  </>;
}
