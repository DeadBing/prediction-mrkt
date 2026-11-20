"use client";

import { Timer } from "lucide-react";
import type { ReactNode } from "react";
import { windowLegendDateTimeOptions } from "@/lib/hourly-reference";
import { formatTimeLeft, windowElapsedPercent } from "@/lib/market-trading";
import type { MarketSummary } from "@/lib/types";
import { usePhase } from "./countdown";
import { useI18n } from "./i18n-provider";
import { LocalDateTime } from "./local-date-time";

/**
 * The market window as a timeline: elapsed share, the betting cutoff and the time left in the current phase. The phase
 * comes from the shared {@link usePhase} helper, so a suspended or scheduled market never shows a betting countdown.
 */
export function HourlyWindow({ market }: { market: Pick<MarketSummary, "status" | "opensAt" | "closesAt" | "tradingClosesAt"> }) {
  const { locale, t } = useI18n();
  const { now, phase, boundaryAt } = usePhase(market);
  const start = Date.parse(market.opensAt);
  const end = Date.parse(market.closesAt);
  const legendFormat = windowLegendDateTimeOptions(start, end);
  const cutoff = market.tradingClosesAt ? Date.parse(market.tradingClosesAt) : Number.NaN;
  const cutoffPercent = Number.isFinite(cutoff) && cutoff > start && cutoff < end ? windowElapsedPercent(start, end, cutoff) : null;
  const elapsed = now === null ? 0 : phase === "awaiting_result" || phase === "inactive" ? 100 : windowElapsedPercent(start, end, now);
  const left = now !== null && boundaryAt !== null ? formatTimeLeft(boundaryAt - now, locale) : null;

  let status: ReactNode = "—";
  if (phase === "trading") status = <>{t("Ставки ещё", "Bets close in")} <strong>{left}</strong></>;
  else if (phase === "observation") status = <>{t("Ставки закрыты · итог через", "Bets closed · result in")} <strong>{left}</strong></>;
  else if (phase === "scheduled") status = left ? <>{t("Откроется через", "Opens in")} <strong>{left}</strong></> : t("Торги по расписанию", "Scheduled");
  else if (phase === "suspended") status = t("Торги приостановлены", "Trading paused");
  else if (phase === "awaiting_result") status = t("Ожидает результата", "Awaiting result");
  else if (phase === "inactive") status = market.status === "settled" ? t("Рассчитан", "Settled") : "—";

  return (
    <div className={`hourly-window is-${phase ?? "pending"}`}>
      <div className="hourly-window-head">
        <span><Timer size={15} aria-hidden="true" />{status}</span>
      </div>
      <div className="hourly-window-track" aria-hidden="true">
        <i style={{ width: `${elapsed}%` }} />
        {cutoffPercent !== null && <b style={{ left: `${cutoffPercent}%` }} />}
      </div>
      <div className="hourly-window-legend">
        <LocalDateTime value={market.opensAt} options={legendFormat} />
        {cutoffPercent !== null && <span style={{ left: `${cutoffPercent}%` }}>{t("стоп ставок", "bets stop")}</span>}
        <LocalDateTime value={market.closesAt} options={legendFormat} />
      </div>
    </div>
  );
}
