export type TradingPilotStatus = "Disabled" | "Scheduled" | "Running" | "Completed" | "Stopped" | "Stale" | "Cleanup";
export type TradingPilotAction = "Scan" | "Place" | "Cancel" | "Connect" | "Stop";
export type TradingPilotResult = "Ok" | "Skipped" | "Error";

export interface TradingPilotTrace {
  at: string;
  bot: string;
  marketId: string | null;
  marketTitle: string | null;
  action: TradingPilotAction;
  status: TradingPilotResult;
  detail: string | null;
}

export interface TradingPilotSnapshot {
  status: TradingPilotStatus;
  startsAt: string | null;
  endsAt: string | null;
  updatedAt: string | null;
  accounts: number;
  markets: number;
  orders: number;
  trades: number;
  botVsBotTrades: number;
  botVsOtherTrades: number;
  volumeAtoms: number;
  feesAtoms: number;
  rejections: number;
  eligibleNow: number;
  recent: TradingPilotTrace[];
}
