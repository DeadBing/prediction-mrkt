import type { Metadata } from "next";
import { TradingFeeControl } from "@/components/trading-fee-control";
import { getAdminApi, isAdminMockMode } from "@/lib/admin-api";

export const metadata: Metadata = { title: "Trading Fees" };
export const dynamic = "force-dynamic";

export default async function TradingFeesPage() {
  return <TradingFeeControl initial={await getAdminApi().getTradingFees()} mockMode={isAdminMockMode()} />;
}
