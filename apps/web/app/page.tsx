import { HomeContent } from "@/components/home-content";
import { predictionMarketApi } from "@/lib/api";
import { brandName } from "@/lib/brand";
import { getServerLocale } from "@/lib/server-locale";

export const dynamic = "force-dynamic";

export default async function HomePage() {
  const locale = await getServerLocale();
  const data = await predictionMarketApi.getHome();

  return <HomeContent data={data} locale={locale} brandName={brandName} />;
}
