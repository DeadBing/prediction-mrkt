import { HomeContent } from "@/components/home-content";
import { predictionMarketApi } from "@/lib/api";
import { brandName } from "@/lib/brand";
import { getServerLocale } from "@/lib/server-locale";
import { jsonLd, pageMetadata, websiteSchema } from "@/lib/seo";
import { pick } from "@/lib/locale";
import { SiteLink as Link } from "@/components/site-link";

export async function generateMetadata() {
  const locale = await getServerLocale();
  return pageMetadata("/", pick(locale, "Premarex — рынки прогнозов на события", "Premarex — event prediction markets"),
    pick(locale, "Прогнозы на криптовалюты, Forex, экономические и природные события. Торгуйте контрактами на виртуальный VUSD без денежной стоимости.",
      "Cryptocurrency, Forex, economic and natural-event predictions. Trade contracts using virtual VUSD with no cash value."), locale);
}

export const dynamic = "force-dynamic";

export default async function HomePage() {
  const locale = await getServerLocale();
  const data = await predictionMarketApi.getHome();

  return <>
    <script type="application/ld+json" dangerouslySetInnerHTML={{ __html: jsonLd(websiteSchema(locale)) }} />
    <header className="shell home-intro">
      <h1>{pick(locale, "Premarex — рынки прогнозов", "Premarex — prediction markets")}</h1>
      <p>{pick(locale, "Криптовалюты, Forex, экономика и природа. Проверяйте свои прогнозы на виртуальный VUSD.",
        "Cryptocurrency, Forex, economy and nature. Test your predictions using virtual VUSD.")}</p>
      <Link href="/how-it-works">{pick(locale, "Как это работает →", "How it works →")}</Link>
    </header>
    <HomeContent data={data} locale={locale} brandName={brandName} />
  </>;
}
