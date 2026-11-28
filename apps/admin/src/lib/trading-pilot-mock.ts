import { marketRows } from "./mock-data";
import type { TradingPilotSnapshot } from "./trading-pilot";

const market = marketRows[0];

export const tradingPilotSnapshot: TradingPilotSnapshot = {
  status: "Completed",
  startsAt: "2026-07-12T10:00:00Z",
  endsAt: "2026-08-11T10:00:00Z",
  updatedAt: "2026-08-11T10:00:03Z",
  accounts: 3,
  markets: 2,
  orders: 18,
  trades: 8,
  botVsBotTrades: 6,
  botVsOtherTrades: 2,
  volumeAtoms: 152_500,
  feesAtoms: 773,
  rejections: 1,
  eligibleNow: 0,
  recent: [
    { at: "2026-08-11T10:00:03Z", bot: "", marketId: null, marketTitle: null, action: "Stop", status: "Ok", detail: null },
    { at: "2026-08-10T21:12:00Z", bot: "pilot-03", marketId: market.id, marketTitle: market.title, action: "Place", status: "Error", detail: "market_not_available" },
    { at: "2026-08-10T21:11:00Z", bot: "pilot-01", marketId: market.id, marketTitle: market.title, action: "Place", status: "Ok", detail: null },
  ],
};
