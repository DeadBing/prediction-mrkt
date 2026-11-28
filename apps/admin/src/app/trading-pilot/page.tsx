import type { Metadata } from "next";
import Link from "next/link";
import { LocalDateTime } from "@/components/local-date-time";
import { TradingPilotRefresh } from "@/components/trading-pilot-refresh";
import { Badge, PageHeader, Stat } from "@/components/ui";
import { getAdminI18n } from "@/i18n/server";
import { getAdminApi, getAdminSession } from "@/lib/admin-api";
import type { Tone } from "@/lib/admin-types";
import { hasPermission } from "@/lib/auth-api";
import { localizedMarketTitle } from "@/lib/catalog-localization";
import { formatNumber } from "@/lib/format";
import { formatTradingFeeAtoms } from "@/lib/trading-fees";
import type { TradingPilotAction, TradingPilotResult, TradingPilotStatus } from "@/lib/trading-pilot";

export const dynamic = "force-dynamic";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("Торговые роботы") };
}

const states = {
  Disabled: { label: "Отключён", tone: "neutral" },
  Scheduled: { label: "Запланирован", tone: "info" },
  Running: { label: "Пилот активен", tone: "positive" },
  Completed: { label: "Завершено", tone: "neutral" },
  Stopped: { label: "Остановлен", tone: "warning" },
  Stale: { label: "Пять минут или дольше без сигнала", tone: "warning" },
  Cleanup: { label: "Снятие оставшихся заявок", tone: "info" },
} satisfies Record<TradingPilotStatus, { label: string; tone: Tone }>;

const actions: Record<TradingPilotAction, string> = {
  Scan: "Проверка каталога", Place: "Выставление заявки", Cancel: "Снятие заявки",
  Connect: "Подключение робота", Stop: "Остановка пилота",
};

const results = {
  Ok: { label: "Успешно", tone: "positive" },
  Skipped: { label: "Пропущено", tone: "neutral" },
  Error: { label: "Ошибка", tone: "danger" },
} satisfies Record<TradingPilotResult, { label: string; tone: Tone }>;

export default async function TradingPilotPage() {
  const [{ locale, t }, pilot, session] = await Promise.all([
    getAdminI18n(), getAdminApi().getTradingPilot(), getAdminSession(),
  ]);
  const canReadMarkets = hasPermission(session, "markets.read");
  const state = states[pilot.status];

  return (
    <div className="page-stack">
      <PageHeader title={t("Торговые роботы")}
        description={t("Заявки и сделки тестовых участников за 30 дней пилота. Страница обновляется каждые 30 секунд.")}
        actions={<TradingPilotRefresh />} />
      <div className="ops-overview-status">
        <Badge tone={state.tone} dot>{t(state.label)}</Badge>
        <span>{t("Начало")} · <LocalDateTime value={pilot.startsAt} /></span>
        <span>{t("Завершение")} · <LocalDateTime value={pilot.endsAt} /></span>
        <span className="ops-overview-status__right">{t("Последний сигнал роботов")} · <LocalDateTime value={pilot.updatedAt} /></span>
      </div>
      <section className="ops-metrics" aria-label={t("Итоги пилота")}>
        <Stat label={t("Тестовые участники")} value={formatNumber(pilot.accounts, locale)} />
        <Stat label={t("Рынки с попыткой торговли")} value={formatNumber(pilot.markets, locale)}
          hint={t("Доступно при последней проверке · {count}", { count: formatNumber(pilot.eligibleNow, locale) })} />
        <Stat label={t("Заявки роботов")} value={formatNumber(pilot.orders, locale)} />
        <Stat label={t("Отклонённые заявки")} value={formatNumber(pilot.rejections, locale)} />
        <Stat label={t("Сделки")} value={formatNumber(pilot.trades, locale)}
          hint={t("Между роботами · {count}", { count: formatNumber(pilot.botVsBotTrades, locale) })} />
        <Stat label={t("Сделки с другими участниками")} value={formatNumber(pilot.botVsOtherTrades, locale)} />
        <Stat label={t("Объём сделок")} value={formatTradingFeeAtoms(pilot.volumeAtoms, locale)} />
        <Stat label={t("Комиссии роботов")} value={formatTradingFeeAtoms(pilot.feesAtoms, locale)} />
      </section>
      <section className="panel panel--flush" aria-labelledby="pilot-trace-heading">
        <div className="panel__header"><h2 id="pilot-trace-heading">{t("Последние действия роботов")}</h2></div>
        {pilot.recent.length === 0 ? <div className="panel-empty">{t("Действий пока нет.")}</div> : (
          <div className="table-scroll">
            <table className="data-table ops-table" aria-labelledby="pilot-trace-heading">
              <thead><tr>
                {["Время", "Участник", "Рынок", "Действие", "Результат", "Код"].map(label => <th key={label} scope="col">{t(label)}</th>)}
              </tr></thead>
              <tbody>{pilot.recent.map((entry, index) => {
                const title = entry.marketTitle ? localizedMarketTitle({ title: entry.marketTitle }, locale) : entry.marketId;
                const result = results[entry.status];
                return (
                  <tr key={`${entry.at}-${index}`}>
                    <td><LocalDateTime value={entry.at} /></td>
                    <td>{entry.bot || t("Система")}</td>
                    <td>{entry.marketId && canReadMarkets
                      ? <Link href={`/markets/${encodeURIComponent(entry.marketId)}`}>{title}</Link>
                      : title ?? "—"}</td>
                    <td>{t(actions[entry.action])}</td>
                    <td><Badge tone={result.tone}>{t(result.label)}</Badge></td>
                    <td>{entry.detail ? <code>{entry.detail}</code> : "—"}</td>
                  </tr>
                );
              })}</tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}
