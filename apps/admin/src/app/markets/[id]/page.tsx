import Link from "next/link";
import { Icon } from "@/components/icon";
import { LocalDateTime } from "@/components/local-date-time";
import { MmControl } from "@/components/mm-control";
import { MarketLifecycleControl } from "@/components/market-lifecycle-control";
import { Badge, LineChart, SectionHeading, Stat } from "@/components/ui";
import { getAdminApi, isAdminApiConfigured } from "@/lib/admin-api";
import { formatContractPrice, formatVusdFromAtoms, marketStatus } from "@/lib/format";

export const metadata = { title: "Мониторинг рынка" };
export const dynamic = "force-dynamic";

export default async function MarketMonitorPage({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  const data = await getAdminApi().getMarket(id);
  const { market } = data;
  const mockMode = !isAdminApiConfigured();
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

  return (
    <div className="page-stack">
      <header className="monitor-header">
        <div>
          <Link href="/events" className="back-link"><Icon name="arrow-left" width={15} height={15} /> События и рынки</Link>
          <div className="monitor-title-row">
            <span className="category-mark">{market.category.slice(0, 1).toUpperCase()}</span>
            <div>
              <span className="monitor-event">{market.eventTitle}</span>
              <h1>{market.title}</h1>
            </div>
          </div>
          <div className="monitor-meta">
            <Badge tone={marketStatus[market.status].tone} dot>{marketStatus[market.status].label}</Badge>
            <span>ID · {market.id}</span>
            <span>Закрытие · <LocalDateTime value={market.closeAt} /></span>
            <span>Sequence · {data.sequence.toLocaleString("ru-RU")}</span>
          </div>
        </div>
        <div className="monitor-header__actions">
          <MarketLifecycleControl marketId={market.id} initialStatus={market.status} mockMode={mockMode} />
        </div>
      </header>

      <section className="market-outcome-strip" aria-label="Цены исходов">
        {outcomes.map((outcome) => <div className={`ticker-price ticker-price--${outcome.slug === "yes" ? "yes" : outcome.slug === "no" ? "no" : "generic"}`} key={outcome.outcomeId}><span>{outcome.title}</span><strong>{formatContractPrice(outcome.price)}</strong><small>{outcome.price}% · последняя сделка или стартовая оценка</small></div>)}
      </section>

      <section className="market-ticker market-ticker--stats">
        <Stat label="Спред основного исхода" value={formatContractPrice(data.spread)} hint={data.mm.runtimeEnabled ? `цель MM · ${formatContractPrice(data.mm.targetSpread)}` : "стакан участников"} />
        <Stat label="Оборот" value={formatVusdFromAtoms(market.volumeAtoms, true)} hint="с открытия" />
        <Stat label="Collateral" value={formatVusdFromAtoms(data.collateralAtoms, true)} hint={`${data.mintedPairs.toLocaleString("ru-RU")} полных комплектов`} tone={collateralSnapshotMatches ? "positive" : data.mintedPairs === 0 ? "neutral" : "warning"} />
        <Stat label="Открытые ордера" value={String(market.openOrders)} hint="в текущем снимке" />
        <div className="market-heartbeat"><span /><div><strong>Снимок API</strong><small>{data.mm.runtimeEnabled ? <>MM · <LocalDateTime value={data.mm.lastHeartbeat} /></> : "System MM · launch off"}</small></div></div>
      </section>

      <div className="monitor-grid">
        <div className="monitor-main">
          <section className="panel chart-panel">
            <div className="panel__header panel__header--chart">
              <div><h2>Цена основного исхода и объём</h2><p>Серверный ряд наблюдений · время браузера</p></div>
              <Badge tone="neutral">{data.probabilityPoints.length} точек</Badge>
            </div>
            <div className="chart-legend"><span><i className="legend-dot legend-dot--indigo" /> {primary.title} <b>{formatContractPrice(primary.price)}</b></span><span><i className="legend-dot legend-dot--green" /> Объём <b>{formatVusdFromAtoms(market.volumeAtoms, true)}</b></span></div>
            {hasPriceHistory ? <><div className="market-chart-wrap">
              <span className="chart-axis chart-axis--top">{probabilityMax.toFixed(1)}%</span><span className="chart-axis chart-axis--middle">{probabilityMiddle.toFixed(1)}%</span><span className="chart-axis chart-axis--bottom">{probabilityMin.toFixed(1)}%</span>
              <LineChart points={data.probabilityPoints} id="probability" height={240} />
              <div className="volume-bars" aria-hidden="true">{data.volumePoints.map((point, index) => <i key={index} style={{ height: `${Math.max(4, (point / volumeMax) * 100)}%` }} />)}</div>
            </div>
            <div className="chart-times"><span>Раньше</span><span>Последние {data.probabilityPoints.length} сделок исхода</span><span>Сейчас</span></div></> : <div className="chart-unavailable"><Icon name="activity" width={20} height={20} /><strong>Истории цены пока нет</strong><small>График появится после двух сделок по исходу «{primary.title}».</small></div>}
          </section>

          {books.map((book) => {
            const spread = book.bestBidAtoms != null && book.bestAskAtoms != null ? (book.bestAskAtoms - book.bestBidAtoms) / 100 : null;
            return <section className="panel panel--flush orderbook-panel" key={book.outcomeId}>
              <div className="panel__header"><div><h2>Книга ордеров · {book.title}</h2><p>Агрегировано по цене · outcome {book.sortOrder + 1}</p></div><div className="orderbook-legend"><span><i className="legend-dot legend-dot--green" /> Bids</span><span><i className="legend-dot legend-dot--red" /> Asks</span></div></div>
              <div className="orderbook-split">
                <OrderBookSide title="Покупка" rows={book.bids} side="bid" />
                <div className="spread-marker"><span>Спред</span><strong>{spread == null ? "—" : formatContractPrice(spread)}</strong></div>
                <OrderBookSide title="Продажа" rows={book.asks} side="ask" />
              </div>
            </section>;
          })}

          <section className="panel panel--flush fills-panel">
            <div className="panel__header"><div><h2>Последние сделки</h2><p>После sequence {data.sequence - 5}</p></div></div>
            <div className="table-scroll"><table className="data-table"><thead><tr><th>Время</th><th>Исход</th><th>Цена</th><th>Количество</th><th>Maker</th><th>Taker</th><th>ID</th></tr></thead><tbody>{data.fills.map((fill) => <tr key={fill.id}><td><LocalDateTime value={fill.time} /></td><td><Badge tone="info">{fill.outcomeTitle ?? fill.outcome}</Badge></td><td><strong>{formatContractPrice(fill.price)}</strong></td><td>{fill.quantity.toLocaleString("ru-RU")}</td><td>{fill.maker}</td><td>{fill.taker}</td><td><code>{fill.id}</code></td></tr>)}</tbody></table></div>
          </section>
        </div>

        <aside className="monitor-side">
          <MmControl marketId={market.id} initial={data.mm} eligibleSystemAccounts={data.eligibleSystemAccounts ?? []} mockMode={mockMode} />
          <section className="panel invariant-panel">
            <SectionHeading title="Снимок контура" description="Не заменяет транзакционный reconciliation" />
            <div className="invariant-list">
              <div><span className="check-pending"><Icon name="layers" width={13} height={13} /></span><span><strong>Полные комплекты</strong><small>{outcomes.length} исхода · {data.mintedPairs.toLocaleString("ru-RU")} комплектов</small></span></div>
              <div><span className={collateralSnapshotMatches ? "check-ok" : "check-pending"}><Icon name={collateralSnapshotMatches ? "check" : "flag"} width={13} height={13} /></span><span><strong>Collateral snapshot</strong><small>{formatVusdFromAtoms(data.collateralAtoms)} / ожидается {formatVusdFromAtoms(expectedCollateral)}</small></span></div>
              <div><span className="check-pending"><Icon name="activity" width={13} height={13} /></span><span><strong>Снимок стакана</strong><small>Sequence {data.sequence.toLocaleString("ru-RU")} · {market.openOrders} открытых ордеров</small></span></div>
              <div><span className={data.mm.runtimeEnabled ? "check-pending" : "check-ok"}><Icon name={data.mm.runtimeEnabled ? "clock" : "shield"} width={13} height={13} /></span><span><strong>System MM runtime</strong><small>{data.mm.runtimeEnabled ? <LocalDateTime value={data.mm.lastHeartbeat} /> : "Отключён конфигурацией запуска"}</small></span></div>
            </div>
            <a href={`/api/admin/markets/${market.id}/reconciliation`} target="_blank" rel="noreferrer" className="panel__footer-link">Открыть reconciliation JSON <Icon name="external" width={15} height={15} /></a>
          </section>
        </aside>
      </div>
    </div>
  );
}

function OrderBookSide({ title, rows, side }: { title: string; rows: Array<{ price: number; quantity: number; total: number }>; side: "bid" | "ask" }) {
  const max = Math.max(1, ...rows.map((row) => row.quantity));
  return (
    <div className={`orderbook-side orderbook-side--${side}`}>
      <div className="orderbook-head"><strong>{title}</strong><span>Цена</span><span>Кол-во</span><span>Накоп.</span></div>
      {rows.length ? rows.map((row) => <div className="orderbook-row" key={row.price}><i style={{ width: `${(row.quantity / max) * 88}%` }} /><span className="orderbook-dot" /><strong>{formatContractPrice(row.price)}</strong><span>{row.quantity.toLocaleString("ru-RU")}</span><span>{row.total.toLocaleString("ru-RU")}</span></div>) : <div className="orderbook-empty">Нет заявок</div>}
    </div>
  );
}
