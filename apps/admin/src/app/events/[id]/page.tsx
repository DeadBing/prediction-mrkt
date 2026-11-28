import type { Metadata } from "next";
import Link from "next/link";
import { notFound } from "next/navigation";
import { Icon } from "@/components/icon";
import { LocalDateTime } from "@/components/local-date-time";
import { Badge, ButtonLink, PageHeader, Stat } from "@/components/ui";
import { getAdminI18n } from "@/i18n/server";
import { getAdminApi, getAdminSession } from "@/lib/admin-api";
import { hasPermission } from "@/lib/auth-api";
import { canResumeEmptyEvent } from "@/lib/event-publication";
import {
  formatSourceSymbol,
  formatSourceProvider,
  localizedCategoryTitle,
  localizedEventTitle,
  localizedMarketTitle,
} from "@/lib/catalog-localization";
import { formatNumber, formatVusdFromAtoms, translatedEventStatus, translatedMarketStatus } from "@/lib/format";
import type { MarketGrouping } from "@/lib/admin-types";

export const dynamic = "force-dynamic";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("Рынки события") };
}

export default async function EventDetailPage({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  const { locale, t } = await getAdminI18n();
  const event = await getAdminApi().getEvent(id);
  if (!event) notFound();
  const canResume = canResumeEmptyEvent(event) && hasPermission(await getAdminSession(), "platform.markets");

  const markets = event.markets ?? [];
  const displayTitle = localizedEventTitle(event, locale);
  const displayCategory = localizedCategoryTitle(event.category, event.categorySlug, locale);
  const openOrders = markets.reduce((total, market) => total + market.openOrders, 0);
  const fills = markets.reduce((total, market) => total + market.fillCount, 0);

  return (
    <div className="page-stack">
      <PageHeader
        eyebrow={`${displayCategory} · ${translatedEventStatus(event.status, t).label}`}
        title={displayTitle}
        description={t("Рынки и торговая активность события.")}
        actions={<ButtonLink href="/events" icon="arrow-left" variant="secondary">{t("Назад к событиям")}</ButtonLink>}
      />

      <div className="summary-row">
        <Stat label={t("Рынки")} value={formatNumber(markets.length, locale)} hint={t("Торгуются · {count}", { count: formatNumber(event.liveMarketsCount, locale) })} />
        <Stat label={t("Открытые ордера")} value={formatNumber(openOrders, locale)} hint={t("в текущем снимке")} tone="info" />
        <Stat label={t("Сделки")} value={formatNumber(fills, locale)} hint={t("за всё время")} tone="positive" />
        <Stat label={t("Объём")} value={formatVusdFromAtoms(event.volumeAtoms, true, locale)} hint={t("за всё время")} />
        <Stat
          label={t("Группировка")}
          value={groupingLabel(event.grouping, t)}
          hint={event.seriesKey ? `${t("Серия")} · ${event.seriesKey}` : t("без серии")}
          tone="info"
        />
      </div>

      <section className="panel panel--flush">
        <div className="table-scroll">
          <table className="data-table events-table">
            <thead>
              <tr>
                <th>{t("Символ")}</th>
                <th>{t("Название")}</th>
                <th>{t("Статус")}</th>
                <th>{t("Торговое окно")}</th>
                <th>{t("Открытые ордера")}</th>
                <th>{t("Уникальные участники")}</th>
                <th>{t("Сделки")}</th>
                <th>{t("Объём")}</th>
                <th>{t("Монитор")}</th>
              </tr>
            </thead>
            <tbody>
              {markets.map((market) => {
                const marketTitle = localizedMarketTitle(market, locale);
                const symbol = formatSourceSymbol(market.sourceSymbol);
                const status = translatedMarketStatus(market.status, t);
                return (
                  <tr key={market.id}>
                    <td><strong>{symbol ?? "—"}</strong><small className="table-subline">{[formatSourceProvider(market.sourceProvider), market.sourceInterval].filter(Boolean).join(" · ") || "—"}</small></td>
                    <td><strong>{marketTitle}</strong><small className="table-subline">{market.id}</small></td>
                    <td><Badge tone={status.tone} dot>{status.label}</Badge></td>
                    <td><LocalDateTime value={market.opensAt} /><small className="table-subline">→ <LocalDateTime value={market.closesAt} /></small></td>
                    <td><strong>{formatNumber(market.openOrders, locale)}</strong></td>
                    <td><strong>{formatNumber(market.uniqueParticipants, locale)}</strong><small className="table-subline">{t("Со сделками · {count}", { count: formatNumber(market.traderCount, locale) })}</small></td>
                    <td><strong>{formatNumber(market.fillCount, locale)}</strong></td>
                    <td><strong>{market.volumeAtoms ? formatVusdFromAtoms(market.volumeAtoms, true, locale) : "—"}</strong></td>
                    <td><Link className="text-link" href={`/markets/${market.id}`} aria-label={t("Открыть рынок {title}", { title: marketTitle })}>{t("Открыть монитор")} <Icon name="arrow-right" width={14} height={14} /></Link></td>
                  </tr>
                );
              })}
              {!markets.length ? <tr><td colSpan={9}><div className="table-empty"><strong>{t("Нет активных рынков")}</strong>{canResume && <Link href={`/events/new?eventId=${encodeURIComponent(event.id)}`}>{t("Продолжить создание рынков")}</Link>}</div></td></tr> : null}
            </tbody>
          </table>
        </div>
        <div className="table-footer"><span>ID · {event.id}</span></div>
      </section>
    </div>
  );
}

function groupingLabel(grouping: MarketGrouping | undefined, t: (message: string) => string): string {
  switch (grouping) {
    case "MutuallyExclusive": return t("Ровно один вариант");
    case "Independent": return t("Независимые рынки");
    default: return t("Один вопрос");
  }
}
