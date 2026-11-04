import type { Metadata } from "next";
import { AutomaticMarketMakingControl } from "@/components/automatic-market-making-control";
import { getAdminApi, isAdminMockMode } from "@/lib/admin-api";

export const metadata: Metadata = { title: "Market Making" };
export const dynamic = "force-dynamic";

export default async function MarketMakingPage() {
  const api = getAdminApi();
  const [classic, automatic] = await Promise.all([api.getMarketMaking(), api.getAutomaticMarketMaking()]);
  return <AutomaticMarketMakingControl initial={automatic} classic={classic} mockMode={isAdminMockMode()} />;
}
