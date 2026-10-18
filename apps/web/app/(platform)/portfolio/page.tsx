import type { Metadata } from "next";
import { redirect } from "next/navigation";
import { PortfolioView } from "@/components/portfolio-view";
import { BackendApiError, isLiveApiConfigured, predictionMarketApi } from "@/lib/api";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";
import { serverSitePath } from "@/lib/server-white-label";
import type { PortfolioSnapshot } from "@/lib/types";

export async function generateMetadata(): Promise<Metadata> {
  const locale = await getServerLocale();
  return { title: pick(locale, "Портфель", "Portfolio"), robots: { index: false, follow: true } };
}
export const dynamic = "force-dynamic";

export default async function PortfolioPage() {
  let portfolio: PortfolioSnapshot;
  try {
    portfolio = await predictionMarketApi.getPortfolio();
  } catch (error) {
    if (error instanceof BackendApiError && error.status === 401) redirect(await serverSitePath("/login"));
    throw error;
  }
  const snapshotKey = [
    portfolio.avatarUrl ?? "",
    portfolio.availableBalance,
    portfolio.reservedBalance,
    portfolio.positionsPnl,
    ...portfolio.positions.map((position) => `${position.id}:${position.quantity}:${position.currentValue}:${position.pnl}`),
    ...portfolio.orders.map((order) => `${order.id}:${order.filled}:${order.quantity}`),
    ...portfolio.orderHistory.map((order) => `${order.id}:${order.status}:${order.filled}:${order.remaining}`),
    ...portfolio.trades.map((trade) => `${trade.id}:${trade.quantity}:${trade.total}`),
    ...portfolio.balanceHistory.map((movement) => `${movement.id}:${movement.amount}`),
  ].join("|");

  return <div className="shell portfolio-page"><PortfolioView key={snapshotKey} portfolio={portfolio} liveMode={isLiveApiConfigured} /></div>;
}
