import { serverSitePath } from "@/lib/server-white-label";
import type { Metadata } from "next";
import { notFound, permanentRedirect } from "next/navigation";
import { predictionMarketApi } from "@/lib/api";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";

export const dynamic = "force-dynamic";

interface MarketPageProps {
  params: Promise<{ slug: string }>;
}

export async function generateMetadata({ params }: MarketPageProps): Promise<Metadata> {
  const locale = await getServerLocale();
  const { slug } = await params;
  const market = await predictionMarketApi.getMarket(slug);
  return { title: market?.title ?? pick(locale, "Рынок не найден", "Market not found") };
}

export default async function MarketPage({ params }: MarketPageProps) {
  const { slug } = await params;
  const market = await predictionMarketApi.getMarket(slug);
  if (!market) notFound();
  permanentRedirect(await serverSitePath(`/markets/id/${market.id}`));
}
