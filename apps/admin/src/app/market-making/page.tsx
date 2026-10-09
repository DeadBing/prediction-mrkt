import type { Metadata } from "next";
import { MarketMakingControl } from "@/components/market-making-control";
import { getAdminApi, isAdminMockMode } from "@/lib/admin-api";

export const metadata: Metadata = { title: "Market Making" };
export const dynamic = "force-dynamic";

export default async function MarketMakingPage() {
  return <MarketMakingControl initial={await getAdminApi().getMarketMaking()} mockMode={isAdminMockMode()} />;
}
