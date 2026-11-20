"use client";

import { priceFractionDigits, strikeComparison } from "@/lib/hourly-reference";
import type { HourlyReferenceSeries } from "./use-hourly-reference";
import { useI18n } from "./i18n-provider";

const CHART_HEIGHT = 48;

/**
 * The underlying price during the current window against the frozen strike: the number that decides an hourly market.
 * Loading keeps the chart's height so the card does not jump; an unavailable feed says so instead of drawing a guess.
 */
export function ReferenceMiniChart({ series, strike, symbol }: { series: HourlyReferenceSeries | undefined; strike: number; symbol: string }) {
  const { localeTag, t } = useI18n();
  const label = symbol.replace("-", "/");
  const digits = priceFractionDigits(symbol);
  const format = (value: number) => value.toLocaleString(localeTag, { minimumFractionDigits: Math.min(2, digits), maximumFractionDigits: digits });

  if (series?.state === "idle") return null;
  if (!series || series.state === "unavailable") {
    return <p className="reference-mini-note">{t(`Цена ${label} сейчас недоступна — порог ${format(strike)}`, `${label} price is unavailable right now — strike ${format(strike)}`)}</p>;
  }
  if (series.state === "empty") {
    return <p className="reference-mini-note">{t(`Котировки ${label} в текущем окне ещё не поступили — порог ${format(strike)}`, `No ${label} quotes in the current window yet — strike ${format(strike)}`)}</p>;
  }
  if (series.state === "loading" || !series.last) {
    return <div className="reference-mini is-loading" aria-busy="true"><span className="sr-only">{t(`Загружаем цену ${label}`, `Loading ${label} price`)}</span></div>;
  }

  const hasLine = series.points.length >= 2;
  const prices = series.points.map((point) => point.price);
  const min = Math.min(strike, ...prices);
  const max = Math.max(strike, ...prices);
  const pad = (max - min) * 0.15 || Math.abs(strike) * 0.0005 || 1;
  const y = (value: number) => CHART_HEIGHT - 4 - ((value - (min - pad)) / (max - min + pad * 2)) * (CHART_HEIGHT - 8);
  const first = series.points[0].at;
  const span = Math.max(1, series.last.at - first);
  const line = hasLine
    ? series.points.map((point) => `${(((point.at - first) / span) * 100).toFixed(2)},${y(point.price).toFixed(2)}`).join(" ")
    : "";
  const { difference, side } = strikeComparison(series.last.price, strike);
  const stale = series.state === "stale";

  return (
    <div className={`reference-mini is-${side}${stale ? " is-stale" : ""}`}>
      <div className="reference-mini-head">
        <span>{label} {stale ? t("последняя цена", "last price") : t("сейчас", "now")} <strong>{format(series.last.price)}</strong></span>
        <em>
          {side === "at"
            ? t("на уровне порога", "at the strike")
            : `${side === "above" ? "+" : "−"}${format(Math.abs(difference))} ${side === "above" ? t("над порогом", "above strike") : t("под порогом", "below strike")}`}
        </em>
      </div>
      {hasLine ? (
        <svg viewBox={`0 0 100 ${CHART_HEIGHT}`} preserveAspectRatio="none" role="img"
          aria-label={t(`Цена ${label} за текущее окно относительно порога ${format(strike)}`, `${label} price in the current window against the ${format(strike)} strike`)}>
          <line x1="0" x2="100" y1={y(strike)} y2={y(strike)} className="reference-mini-strike" vectorEffect="non-scaling-stroke" />
          <polyline points={line} className="reference-mini-line" vectorEffect="non-scaling-stroke" />
        </svg>
      ) : null}
      <div className="reference-mini-foot">
        <span>{t("Порог", "Strike")} {format(strike)}</span>
        {stale ? <span>{t("данные устарели", "data is stale")}</span> : null}
      </div>
    </div>
  );
}
