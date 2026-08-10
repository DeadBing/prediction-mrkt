import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { MarketPageContent } from "@/components/market-page-content";
import { isLiveApiConfigured, predictionMarketApi } from "@/lib/api";

export const dynamic = "force-dynamic";

interface MarketByIdPageProps {
  params: Promise<{ id: string }>;
}

export async function generateMetadata({ params }: MarketByIdPageProps): Promise<Metadata> {
  const { id } = await params;
  const market = await predictionMarketApi.getMarketById(id);
  return {
    title: market?.title ?? "Рынок не найден",
    alternates: market ? { canonical: `/markets/id/${market.id}` } : undefined,
  };
}

export default async function MarketByIdPage({ params }: MarketByIdPageProps) {
  const { id } = await params;
  const market = await predictionMarketApi.getMarketById(id);
  if (!market) notFound();

  return <MarketPageContent market={market} liveMode={isLiveApiConfigured} />;
}
