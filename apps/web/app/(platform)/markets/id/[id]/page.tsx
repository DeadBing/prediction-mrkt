import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { MarketPageContent } from "@/components/market-page-content";
import { isLiveApiConfigured, predictionMarketApi } from "@/lib/api";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";
import { sitePageMetadata as pageMetadata } from "@/lib/server-page-metadata";

export const dynamic = "force-dynamic";

interface MarketByIdPageProps {
  params: Promise<{ id: string }>;
  searchParams: Promise<{ outcome?: string | string[] }>;
}

export async function generateMetadata({ params }: Pick<MarketByIdPageProps, "params">): Promise<Metadata> {
  const locale = await getServerLocale();
  const { id } = await params;
  const market = await predictionMarketApi.getMarketById(id);
  if (!market) return { title: pick(locale, "Рынок не найден", "Market not found"), robots: { index: false } };
  return pageMetadata(`/markets/id/${market.id}`, market.title, market.description, locale);
}

export default async function MarketByIdPage({ params, searchParams }: MarketByIdPageProps) {
  const { id } = await params;
  const { outcome } = await searchParams;
  const market = await predictionMarketApi.getMarketById(id);
  if (!market) notFound();

  // A link that quotes one side opens that side's ticket. An unknown value falls back to the first outcome.
  const requested = Array.isArray(outcome) ? outcome[0] : outcome;
  return <MarketPageContent market={market} liveMode={isLiveApiConfigured} initialOutcomeId={requested} />;
}
