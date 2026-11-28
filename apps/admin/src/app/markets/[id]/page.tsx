import type { Metadata } from "next";
import Link from "next/link";
import { Icon } from "@/components/icon";
import { LocalDateTime } from "@/components/local-date-time";
import { hasPermission } from "@/lib/auth-api";
import { GroupResolutionReview } from "@/components/group-resolution-review";
import { FootballProtocol } from "@/components/football-protocol";
import { MmControl } from "@/components/mm-control";
import { MarketLifecycleControl } from "@/components/market-lifecycle-control";
import { Badge, LineChart, SectionHeading, Stat } from "@/components/ui";
import { getAdminApi, getAdminSession, isAdminMockMode } from "@/lib/admin-api";
import { formatContractPrice, formatNumber, formatVusdFromAtoms, translatedMarketStatus } from "@/lib/format";
import { getAdminI18n } from "@/i18n/server";
import type { AdminLocale, TranslationValues } from "@/i18n/core";
import { localizedCategoryTitle, localizedEventTitle, localizedMarketTitle } from "@/lib/catalog-localization";
import type { AdminMarketActor } from "@/lib/admin-types";
import { formatTradingFeeAtoms, formatTradingFeeRate } from "@/lib/trading-fees";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("Мониторинг рынка") };
}
export const dynamic = "force-dynamic";
const OPEN_ORDERS_PAGE_SIZE = 20;

export default async function MarketMonitorPage({ params, searchParams }: { params: Promise<{ id: string }>; searchParams: Promise<{ ordersPage?: string }> }) {
  const { locale, t } = await getAdminI18n();
  const { id } = await params;
  const query = await searchParams;
  const requestedOrdersPage = Math.max(1, Number.parseInt(query.ordersPage ?? "1", 10) || 1);
  const data = await getAdminApi().getMarket(id, { openOrdersPage: requestedOrdersPage, openOrdersPageSize: OPEN_ORDERS_PAGE_SIZE });
  const { market } = data;
  const displayMarketTitle = localizedMarketTitle(market, locale);
  const displayEventTitle = localizedEventTitle({ title: market.eventTitle, markets: [market] }, locale);
  const displayCategory = localizedCategoryTitle(market.category, market.categorySlug, locale);
  const mockMode = isAdminMockMode();
  const session = await getAdminSession();
  const canManageMarkets = hasPermission(session, "platform.markets");
  const canReadMm = hasPermission(session, "platform.market-making");
  const groupReview = canManageMarkets && (market.template === "NaturalEarthquake" || market.template === "EconomicRelease")
    ? await getAdminApi().getGroupReview(market.id) : null;
  const protocol = market.template === "FootballMatch" && canManageMarkets ? await getAdminApi().getFootballProtocol(market.id) : null;
  const outcomes = market.outcomes?.length ? market.outcomes : [
    { outcomeId: `${market.id}:yes`, slug: "yes", title: "ДА", sortOrder: 0, price: market.yesPrice },
    { outcomeId: `${market.id}:no`, slug: "no", title: "НЕТ", sortOrder: 1, price: market.noPrice },
  ];
  const books = data.books?.length ? [...data.books].sort((left, right) => left.sortOrder - right.sortOrder) : [
    {
      outcomeId: outcomes[0].outcomeId,
      slug: outcomes[0].slug,
      title: outcomes[0].title,
      sortOrder: 0,
      bestBidAtoms: data.yesBids[0]?.price == null ? null : data.yesBids[0].price * 100,
      bestAskAtoms: data.yesAsks[0]?.price == null ? null : data.yesAsks[0].price * 100,
      bids: data.yesBids,
      asks: data.yesAsks,
    },
  ];
  const primary = outcomes[0];
  const probabilityMax = Math.max(...data.probabilityPoints, primary.price);
  const probabilityMin = Math.min(...data.probabilityPoints, primary.price);
  const probabilityMiddle = (probabilityMax + probabilityMin) / 2;
  const volumeMax = Math.max(1, ...data.volumePoints);
  const hasPriceHistory = data.probabilityPoints.length >= 2;
  const expectedCollateral = data.mintedPairs * 10_000;
  const collateralSnapshotMatches = data.mintedPairs > 0 && data.collateralAtoms === expectedCollateral;
  const individualOpenOrders = data.openOrders ?? [];
  const openOrdersTotal = data.openOrdersTotal ?? market.openOrders;
  const openOrdersPageSize = data.openOrdersPageSize ?? OPEN_ORDERS_PAGE_SIZE;
  const openOrdersPage = data.openOrdersPage ?? requestedOrdersPage;
  const openOrdersTotalPages = Math.max(1, Math.ceil(openOrdersTotal / openOrdersPageSize));
  const openOrdersFrom = openOrdersTotal === 0 ? 0 : (openOrdersPage - 1) * openOrdersPageSize + 1;
  const openOrdersTo = Math.min(openOrdersTotal, openOrdersFrom + individualOpenOrders.length - 1);
  const ordersPageHref = (page: number) => `/markets/${encodeURIComponent(id)}?ordersPage=${page}#individual-orders`;
  const shownHumanParticipantCount = new Set(individualOpenOrders
    .map((order) => order.user?.id)
    .filter((userId): userId is string => Boolean(userId))).size;
  const humanParticipantCount = data.openOrderHumanParticipantsTotal ?? shownHumanParticipantCount;

  return (
    <div className="page-stack">
      <header className="monitor-header">
        <div>
          <Link href={market.eventId ? `/events/${market.eventId}` : "/events"} className="back-link"><Icon name="arrow-left" width={15} height={15} /> {t(market.eventId ? "Назад к событию" : "События и рынки")}</Link>
          <div className="monitor-title-row">
            <span className="category-mark">{displayCategory.slice(0, 1).toUpperCase()}</span>
            <div>
              <span className="monitor-event">{displayEventTitle}</span>
              <h1>{displayMarketTitle}</h1>
            </div>
          </div>
          <div className="monitor-meta">
            <Badge tone={translatedMarketStatus(market.status, t).tone} dot>{translatedMarketStatus(market.status, t).label}</Badge>
            <span>ID · {market.id}</span>
            <span>{t("Закрытие")} · <LocalDateTime value={market.closeAt} /></span>
            <span>Sequence · {formatNumber(data.sequence, locale)}</span>
          </div>
        </div>
        <div className="monitor-header__actions">
          {(mockMode || hasPermission(session, "platform.markets")) && <MarketLifecycleControl marketId={market.id} initialStatus={market.status} mockMode={mockMode} />}
        </div>
      </header>

      {groupReview && session && <GroupResolutionReview marketId={market.id} view={groupReview} adminId={session.id} />}
      {protocol && session && <FootballProtocol key={protocol.matchId} initial={protocol} adminId={session.id} mockMode={mockMode} />}
      <section className="market-outcome-strip" aria-label={t("Цены исходов")}>
        {outcomes.map((outcome) => <div className={`ticker-price ticker-price--${outcome.slug === "yes" ? "yes" : outcome.slug === "no" ? "no" : "generic"}`} key={outcome.outcomeId}><span>{t(outcome.title)}</span><strong>{formatContractPrice(outcome.price, locale)}</strong><small>{new Intl.NumberFormat(locale === "en" ? "en-US" : "ru-RU", { maximumFractionDigits: 2 }).format(outcome.price)}% · {t("Последняя сделка или стартовая оценка")}</small></div>)}
      </section>

      <section className="market-ticker market-ticker--stats">
        <Stat label={t("Спред основного исхода")} value={formatContractPrice(data.spread, locale)} hint={data.mm.runtimeEnabled ? t("цель MM · {value}", { value: formatContractPrice(data.mm.targetSpread, locale) }) : t("стакан участников")} />
        <Stat label={t("Оборот")} value={formatVusdFromAtoms(market.volumeAtoms, true, locale)} hint={t("с открытия")} />
        <Stat label={t("Обеспечение")} value={formatVusdFromAtoms(data.collateralAtoms, true, locale)} hint={t("Полные комплекты · {count}", { count: formatNumber(data.mintedPairs, locale) })} tone={collateralSnapshotMatches ? "positive" : data.mintedPairs === 0 ? "neutral" : "warning"} />
        <Stat label={t("Открытые ордера")} value={formatNumber(market.openOrders, locale)} hint={t("в текущем снимке")} />
        {canReadMm && <div className="market-heartbeat"><span /><div><strong>{t("Снимок API")}</strong><small>{data.mm.runtimeEnabled ? <>MM · <LocalDateTime value={data.mm.lastHeartbeat} /></> : t("System MM · запуск отключён")}</small></div></div>}
      </section>

      <div className="monitor-grid">
        <div className="monitor-main">
          <section className="panel chart-panel">
            <div className="panel__header panel__header--chart">
              <div><h2>{t("Цена основного исхода и объём")}</h2><p>{t("Серверный ряд наблюдений · время браузера")}</p></div>
              <Badge tone="neutral">{t("Точек · {count}", { count: formatNumber(data.probabilityPoints.length, locale) })}</Badge>
            </div>
            <div className="chart-legend"><span><i className="legend-dot legend-dot--indigo" /> {t(primary.title)} <b>{formatContractPrice(primary.price, locale)}</b></span><span><i className="legend-dot legend-dot--green" /> {t("Объём")} <b>{formatVusdFromAtoms(market.volumeAtoms, true, locale)}</b></span></div>
            {hasPriceHistory ? <><div className="market-chart-wrap">
              <span className="chart-axis chart-axis--top">{probabilityMax.toFixed(1)}%</span><span className="chart-axis chart-axis--middle">{probabilityMiddle.toFixed(1)}%</span><span className="chart-axis chart-axis--bottom">{probabilityMin.toFixed(1)}%</span>
              <LineChart points={data.probabilityPoints} id="probability" height={240} label={t("График динамики")} />
              <div className="volume-bars" aria-hidden="true">{data.volumePoints.map((point, index) => <i key={index} style={{ height: `${Math.max(4, (point / volumeMax) * 100)}%` }} />)}</div>
            </div>
            <div className="chart-times"><span>{t("Раньше")}</span><span>{t("Последние сделки · {count}", { count: formatNumber(data.probabilityPoints.length, locale) })}</span><span>{t("Сейчас")}</span></div></> : <div className="chart-unavailable"><Icon name="activity" width={20} height={20} /><strong>{t("Истории цены пока нет")}</strong><small>{t("График появится после двух сделок по исходу «{outcome}».", { outcome: t(primary.title) })}</small></div>}
          </section>

          {books.map((book) => {
            const spread = book.bestBidAtoms != null && book.bestAskAtoms != null ? (book.bestAskAtoms - book.bestBidAtoms) / 100 : null;
            return <section className="panel panel--flush orderbook-panel" key={book.outcomeId}>
              <div className="panel__header"><div><h2>{t("Книга ордеров · {outcome}", { outcome: t(book.title) })}</h2><p>{t("Агрегировано по цене · outcome {index}", { index: book.sortOrder + 1 })}</p></div><div className="orderbook-legend"><span><i className="legend-dot legend-dot--green" /> {t("Заявки на покупку")}</span><span><i className="legend-dot legend-dot--red" /> {t("Заявки на продажу")}</span></div></div>
              <div className="orderbook-split">
                <OrderBookSide title={t("Покупка")} rows={book.bids} side="bid" locale={locale} t={t} />
                <div className="spread-marker"><span>{t("Спред")}</span><strong>{spread == null ? "—" : formatContractPrice(spread, locale)}</strong></div>
                <OrderBookSide title={t("Продажа")} rows={book.asks} side="ask" locale={locale} t={t} />
              </div>
            </section>;
          })}

          <section className="panel panel--flush order-details-panel" id="individual-orders">
            <div className="panel__header order-details-header">
              <div><h2>{t("Заявки по пользователям")}</h2><p>{t("Неагрегированный список открытых заявок и их владельцев.")}</p></div>
              <div className="order-details-summary">
                <Badge tone="neutral">{t("Открытые ордера")} · {formatNumber(openOrdersTotal, locale)}</Badge>
                <Badge tone="info">{t("Реальные участники · {count}", { count: formatNumber(humanParticipantCount, locale) })}</Badge>
              </div>
            </div>
            <div className="table-scroll">
              <table className="data-table order-details-table">
                <thead><tr><th>{t("Время")}</th><th>{t("Пользователь / аккаунт")}</th><th>{t("Исход")}</th><th>{t("Сторона")}</th><th>{t("Цена")}</th><th>{t("Количество")}</th><th>{t("Исполнено")}</th><th>{t("Осталось")}</th><th>{t("Источник / TIF")}</th><th>ID</th></tr></thead>
                <tbody>
                  {individualOpenOrders.map((order) => (
                    <tr key={order.id}>
                      <td><LocalDateTime value={order.createdAt} /></td>
                      <td><ActorIdentity actor={{ accountId: order.accountId, accountKind: order.accountKind, accountName: order.accountName, user: order.user }} t={t} /></td>
                      <td><Badge tone="info">{t(order.outcomeTitle)}</Badge></td>
                      <td><Badge tone={order.side.toLocaleLowerCase("en") === "buy" ? "positive" : "danger"}>{t(order.side.toLocaleLowerCase("en") === "buy" ? "Покупка" : "Продажа")}</Badge></td>
                      <td><strong>{formatContractPrice(order.price, locale)}</strong></td>
                      <td>{formatNumber(order.quantity, locale)}</td>
                      <td>{formatNumber(order.filledQuantity, locale)}</td>
                      <td><strong>{formatNumber(order.remainingQuantity, locale)}</strong></td>
                      <td><span className="order-source"><strong>{orderSourceLabel(order.source, t)}</strong><small>{timeInForceLabel(order.timeInForce)} · {orderStatusLabel(order.status, t)}</small></span></td>
                      <td><code className="entity-id" title={order.id}>{order.id}</code></td>
                    </tr>
                  ))}
                  {!individualOpenOrders.length ? <tr><td colSpan={10}><div className="table-empty"><strong>{t("Открытых заявок пока нет")}</strong><span>{t("Заявки появятся здесь сразу после приёма matching engine.")}</span></div></td></tr> : null}
                </tbody>
              </table>
            </div>
            {openOrdersTotalPages > 1 ? <div className="table-footer"><span>{t("Заявки {from}–{to} из {total}", { from: formatNumber(openOrdersFrom, locale), to: formatNumber(openOrdersTo, locale), total: formatNumber(openOrdersTotal, locale) })}</span><div className="table-pagination"><span className="sr-only">{t("Страница {page} из {total}", { page: formatNumber(openOrdersPage, locale), total: formatNumber(openOrdersTotalPages, locale) })}</span>{openOrdersPage > 1 ? <Link className="pagination-button" href={ordersPageHref(openOrdersPage - 1)} aria-label={t("Предыдущая страница")}>‹</Link> : <span className="pagination-button pagination-button--disabled" aria-hidden="true">‹</span>}<b>{formatNumber(openOrdersPage, locale)}</b>{openOrdersPage < openOrdersTotalPages ? <Link className="pagination-button" href={ordersPageHref(openOrdersPage + 1)} aria-label={t("Следующая страница")}>›</Link> : <span className="pagination-button pagination-button--disabled" aria-hidden="true">›</span>}</div></div> : null}
          </section>

          <section className="panel panel--flush fills-panel">
            <div className="panel__header"><div><h2>{t("Последние сделки")}</h2><p>{t("После sequence {sequence}", { sequence: formatNumber(data.sequence - 5, locale) })}</p></div></div>
            <div className="table-scroll"><table className="data-table fills-details-table"><thead><tr><th>{t("Время")}</th><th>{t("Исход")}</th><th>{t("Цена")}</th><th>{t("Количество")}</th><th>{t("Мейкер")}</th><th>{t("Тейкер")}</th><th>{t("Комиссия Maker")}</th><th>{t("Комиссия Taker")}</th><th>{t("Профиль комиссии")}</th><th>{t("Тип / группа")}</th><th>ID</th></tr></thead><tbody>{data.fills.map((fill) => <tr key={fill.id}><td><LocalDateTime value={fill.time} /></td><td><Badge tone="info">{t(fill.outcomeTitle ?? fill.outcome)}</Badge></td><td><strong>{formatContractPrice(fill.price, locale)}</strong></td><td>{formatNumber(fill.quantity, locale)}</td><td><ActorIdentity actor={fill.makerActor} fallback={fill.maker} t={t} /></td><td><ActorIdentity actor={fill.takerActor} fallback={fill.taker} t={t} /></td><td>{formatTradingFeeAtoms(fill.makerFeeAtoms, locale)}<small>{formatTradingFeeRate(fill.makerFeeRate, locale)}</small></td><td>{formatTradingFeeAtoms(fill.takerFeeAtoms, locale)}<small>{formatTradingFeeRate(fill.takerFeeRate, locale)}</small></td><td><code title={fill.feeProfileId ?? undefined}>{fill.feeProfileId ?? "—"}</code><small>#{fill.feeProfileRevision}</small></td><td><span className="order-source"><strong>{t(fill.kind === "Trade" ? "Сделка" : fill.kind === "CompleteSetMint" ? "Mint полного комплекта" : fill.kind)}</strong><small><code title={fill.executionGroupId}>{fill.executionGroupId}</code> · #{formatNumber(fill.executionIndex, locale)}</small></span></td><td><code className="entity-id" title={fill.id}>{fill.id}</code></td></tr>)}{!data.fills.length ? <tr><td colSpan={11}><div className="table-empty"><strong>{t("Сделок пока нет")}</strong><span>{t("Совершённые сделки появятся после исполнения заявок.")}</span></div></td></tr> : null}</tbody></table></div>
          </section>
        </div>

        <aside className="monitor-side">
          {canReadMm && <MmControl key={market.id} marketId={market.id} initial={data.mm} mockMode={mockMode} />}
          <section className="panel invariant-panel">
            <SectionHeading title={t("Снимок контура")} description={t("Не заменяет транзакционный reconciliation")} />
            <div className="invariant-list">
              <div><span className="check-pending"><Icon name="layers" width={13} height={13} /></span><span><strong>{t("Полные комплекты")}</strong><small>{t("Исходов: {outcomes} · комплектов: {sets}", { outcomes: formatNumber(outcomes.length, locale), sets: formatNumber(data.mintedPairs, locale) })}</small></span></div>
              <div><span className={collateralSnapshotMatches ? "check-ok" : "check-pending"}><Icon name={collateralSnapshotMatches ? "check" : "flag"} width={13} height={13} /></span><span><strong>{t("Снимок обеспечения")}</strong><small>{formatVusdFromAtoms(data.collateralAtoms, false, locale)} / {t("Ожидается {expected}", { expected: formatVusdFromAtoms(expectedCollateral, false, locale) })}</small></span></div>
              <div><span className="check-pending"><Icon name="activity" width={13} height={13} /></span><span><strong>{t("Снимок стакана")}</strong><small>{t("Sequence {sequence} · открытых ордеров {orders}", { sequence: formatNumber(data.sequence, locale), orders: formatNumber(market.openOrders, locale) })}</small></span></div>
              {canReadMm && <div><span className={data.mm.runtimeEnabled ? "check-pending" : "check-ok"}><Icon name={data.mm.runtimeEnabled ? "clock" : "shield"} width={13} height={13} /></span><span><strong>{t("Runtime системного MM")}</strong><small>{data.mm.runtimeEnabled ? <LocalDateTime value={data.mm.lastHeartbeat} /> : t("Отключён конфигурацией запуска")}</small></span></div>}
            </div>
            {canManageMarkets && <a href={`/api/admin/markets/${market.id}/reconciliation`} target="_blank" rel="noreferrer" className="panel__footer-link">{t("Открыть reconciliation JSON")} <Icon name="external" width={15} height={15} /></a>}
          </section>
        </aside>
      </div>
    </div>
  );
}

function ActorIdentity({ actor, fallback, t }: { actor?: AdminMarketActor | null; fallback?: string; t: (message: string, values?: TranslationValues) => string }) {
  if (actor?.user) {
    return (
      <span className="order-actor">
        <Link className="order-actor__name" href={`/users?q=${encodeURIComponent(actor.user.email)}`} aria-label={t("Открыть пользователя {email}", { email: actor.user.email })}>{actor.user.displayName}</Link>
        <small>@{actor.user.handle} · {actor.user.email}</small>
      </span>
    );
  }
  if (!actor || actor.accountKind === "ExternalParticipant" || actor.accountKind === "User") return <span>{t("Участник")}</span>;
  return (
    <span className="order-actor order-actor--system">
      <Badge tone="neutral">{t("Системный аккаунт")}</Badge>
      <small>{actor?.accountName ?? fallback ?? "—"} · {accountKindLabel(actor?.accountKind, t)}</small>
    </span>
  );
}

function orderSourceLabel(value: string, t: (message: string) => string) {
  if (value === "Limit") return t("Лимитная заявка");
  if (value === "Quick") return t("Быстрая заявка");
  if (value === "MarketMaker") return t("Заявка маркет-мейкера");
  return value;
}

function orderStatusLabel(value: string, t: (message: string) => string) {
  if (value === "Open") return t("Открыта");
  if (value === "PartiallyFilled") return t("Частично исполнена");
  return value;
}

function timeInForceLabel(value: string) {
  if (value === "GoodTillCancelled") return "GTC";
  if (value === "ImmediateOrCancel") return "IOC";
  if (value === "FillOrKill") return "FOK";
  return value;
}

function accountKindLabel(value: string | undefined, t: (message: string) => string) {
  if (value === "TradingFeeRevenue") return t("Доход от торговых комиссий");
  if (value === "SystemMarketMaker" || value === "MarketMakerRisk") return t("Системный маркет-мейкер");
  if (value === "User") return t("Пользовательский кошелёк");
  return value ?? "—";
}

function OrderBookSide({ title, rows, side, locale, t }: { title: string; rows: Array<{ price: number; quantity: number; total: number }>; side: "bid" | "ask"; locale: AdminLocale; t: (message: string, values?: TranslationValues) => string }) {
  const max = Math.max(1, ...rows.map((row) => row.quantity));
  return (
    <div className={`orderbook-side orderbook-side--${side}`}>
      <div className="orderbook-head"><strong>{title}</strong><span>{t("Цена")}</span><span>{t("Кол-во")}</span><span>{t("Накоп.")}</span></div>
      {rows.length ? rows.map((row) => <div className="orderbook-row" key={row.price}><i style={{ width: `${(row.quantity / max) * 88}%` }} /><span className="orderbook-dot" /><strong>{formatContractPrice(row.price, locale)}</strong><span>{formatNumber(row.quantity, locale)}</span><span>{formatNumber(row.total, locale)}</span></div>) : <div className="orderbook-empty">{t("Нет заявок")}</div>}
    </div>
  );
}
