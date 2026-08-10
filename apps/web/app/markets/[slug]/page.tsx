import type { Metadata } from "next";
import { notFound, permanentRedirect } from "next/navigation";
import { predictionMarketApi } from "@/lib/api";

export const dynamic = "force-dynamic";

interface MarketPageProps {
  params: Promise<{ slug: string }>;
}

export async function generateMetadata({ params }: MarketPageProps): Promise<Metadata> {
  const { slug } = await params;
  const market = await predictionMarketApi.getMarket(slug);
  return { title: market?.title ?? "Рынок не найден" };
}

export default async function MarketPage({ params }: MarketPageProps) {
  const { slug } = await params;
  const market = await predictionMarketApi.getMarket(slug);
  if (!market) notFound();
  permanentRedirect(`/markets/id/${market.id}`);
}
