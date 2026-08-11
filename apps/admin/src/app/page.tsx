import Link from "next/link";
import { Badge, ButtonLink, PageHeader, SectionHeading } from "@/components/ui";
import { Icon } from "@/components/icon";
import { LocalDateTime } from "@/components/local-date-time";
import { getAdminApi } from "@/lib/admin-api";
import type { ResolutionCandidate } from "@/lib/admin-types";
import { formatContractPrice, formatVusdFromAtoms, marketStatus } from "@/lib/format";

export const dynamic = "force-dynamic";

const resolutionLabel = (resolution: ResolutionCandidate) => {
  const selected = resolution.outcomes?.find((outcome) => outcome.id === resolution.proposedWinningOutcomeId);
  if (selected) return selected.title.length > 7 ? `${selected.title.slice(0, 6)}…` : selected.title;
  return resolution.proposedOutcome === "CANCEL" ? "VOID" : resolution.proposedOutcome;
};

const resolutionTone = (resolution: ResolutionCandidate) => {
  if (!resolution.proposedWinningOutcomeId) return "cancel";
  const slug = resolution.outcomes?.find((outcome) => outcome.id === resolution.proposedWinningOutcomeId)?.slug.toLowerCase();
  return slug === "yes" ? "yes" : slug === "no" ? "no" : "generic";
};

export default async function DashboardPage() {
  const data = await getAdminApi().getDashboard();

  return (
    <div className="page-stack">
      <PageHeader
        eyebrow="Операционный обзор"
        title="Панель управления"
        description="Актуальный снимок каталогов, расчётов и фоновых процессов."
        actions={
          <>
            <ButtonLink href="/audit" variant="secondary" icon="shield">Системный журнал</ButtonLink>
            <ButtonLink href="/events/new" icon="plus">Создать событие</ButtonLink>
          </>
        }
      />

      <section className="trust-ribbon" aria-label="Операционный пульс платформы">
        <div className="trust-ribbon__title">
          <span className="trust-ribbon__orb"><i /></span>
          <div>
            <strong>Операционный пульс</strong>
            <span>Текущий серверный снимок</span>
          </div>
        </div>
        <div className="trust-ribbon__signal">
          <span>Journal entry sum</span>
          <strong>{formatVusdFromAtoms(data.platform.ledgerDriftAtoms)}</strong>
        </div>
        <div className="trust-ribbon__signal">
          <span>Outbox lag</span>
          <strong>{data.platform.outboxLagSeconds} сек</strong>
        </div>
        <div className="trust-ribbon__signal">
          <span>Outbox dead letters</span>
          <strong>{data.platform.outboxDeadLetters.toLocaleString("ru-RU")}</strong>
        </div>
        <div className="trust-ribbon__signal">
          <span>Ждут решения</span>
          <strong>{data.resolutions.length.toLocaleString("ru-RU")}</strong>
        </div>
        <Link href="/jobs" className="trust-ribbon__link">Диагностика <Icon name="arrow-right" width={15} height={15} /></Link>
      </section>

      <section className="metric-grid" aria-label="Ключевые показатели">
        {data.metrics.map((metric) => (
          <article className="metric-card" key={metric.label}>
            <div className="metric-card__header">
              <span>{metric.label}</span>
              <Badge tone="neutral">snapshot</Badge>
            </div>
            <div className="metric-card__body">
              <div>
                <strong>{metric.value}</strong>
                <div className={`metric-card__delta metric-card__delta--${metric.tone}`}>
                  {metric.delta.startsWith("+") ? <Icon name="arrow-up" width={13} height={13} /> : null}
                  {metric.delta}
                </div>
                <small>{metric.detail}</small>
              </div>
            </div>
          </article>
        ))}
      </section>

      <section>
        <SectionHeading title="Очереди внимания" description="Приоритеты собраны по SLA и риску для расчётов" />
        <div className="queue-grid">
          {data.queues.map((queue) => (
            <Link href={queue.href} className={`queue-card queue-card--${queue.tone}`} key={queue.id}>
              <span className="queue-card__icon">
                <Icon name={queue.id === "resolution" ? "flag" : queue.id === "users" ? "users" : queue.id === "jobs" ? "terminal" : "document"} width={20} height={20} />
              </span>
              <span className="queue-card__copy">
                <strong>{queue.title}</strong>
                <small>{queue.description}</small>
                <em>{queue.sla}</em>
              </span>
              <b>{queue.count}</b>
              <Icon name="arrow-right" width={17} height={17} />
            </Link>
          ))}
        </div>
      </section>

      <div className="dashboard-columns">
        <section className="panel panel--flush dashboard-markets">
          <div className="panel__header">
            <div>
              <h2>Рынки в эфире</h2>
              <p>Ликвидность, цены и открытые ордера</p>
            </div>
            <Link href="/events" className="text-link">Все рынки <Icon name="arrow-right" width={15} height={15} /></Link>
          </div>
          <div className="table-scroll">
            <table className="data-table markets-table">
              <thead>
                <tr>
                  <th>Рынок</th>
                  <th>Цена</th>
                  <th>Оборот</th>
                  <th>Ордера</th>
                  <th>Закрытие</th>
                  <th><span className="sr-only">Открыть</span></th>
                </tr>
              </thead>
              <tbody>
                {data.liveMarkets.map((market) => (
                  <tr key={market.id}>
                    <td>
                      <Link className="market-cell" href={`/markets/${market.id}`}>
                        <span className={`category-mark category-mark--${market.category.toLowerCase()}`}>{market.category.slice(0, 1)}</span>
                        <span>
                          <strong>{market.title}</strong>
                          <small>{market.eventTitle}</small>
                        </span>
                      </Link>
                    </td>
                    <td><div className="binary-price"><b>Да {formatContractPrice(market.yesPrice)}</b><span>Нет {formatContractPrice(market.noPrice)}</span></div></td>
                    <td><strong>{formatVusdFromAtoms(market.volumeAtoms, true)}</strong></td>
                    <td>{market.openOrders}</td>
                    <td>
                      <Badge tone={marketStatus[market.status].tone} dot>{marketStatus[market.status].label}</Badge>
                      <small className="table-subline"><LocalDateTime value={market.closeAt} /></small>
                    </td>
                    <td><Link className="table-arrow" href={`/markets/${market.id}`} aria-label="Открыть монитор"><Icon name="arrow-right" width={17} height={17} /></Link></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>

        <section className="panel resolution-queue">
          <div className="panel__header panel__header--compact">
            <div>
              <h2>Ждут решения</h2>
              <p>Ручная проверка результата</p>
            </div>
            <Badge tone="warning">{data.resolutions.length}</Badge>
          </div>
          <div className="resolution-mini-list">
            {data.resolutions.map((resolution, index) => (
              <Link href={`/resolution?selected=${resolution.id}`} className="resolution-mini" key={resolution.id}>
                <span className={`outcome-badge outcome-badge--${resolutionTone(resolution)}`}>{resolutionLabel(resolution)}</span>
                <span>
                  <strong>{resolution.marketTitle}</strong>
                  <small>{resolution.sourceName}</small>
                  <em>{formatVusdFromAtoms(resolution.exposureAtoms, true)} экспозиции</em>
                </span>
                <span className="resolution-mini__rank">0{index + 1}</span>
              </Link>
            ))}
          </div>
          <Link href="/resolution" className="panel__footer-link">Открыть центр решений <Icon name="arrow-right" width={15} height={15} /></Link>
        </section>
      </div>

      <section className="panel jobs-strip">
        <div className="jobs-strip__intro">
          <span className="section-icon"><Icon name="terminal" width={20} height={20} /></span>
          <div><strong>Фоновые процессы</strong><small>{data.jobs.filter((job) => job.status === "healthy").length} из {data.jobs.length} работают штатно</small></div>
        </div>
        {data.jobs.slice(0, 4).map((job) => (
          <div className="job-pulse" key={job.id}>
            <span className={`status-light status-light--${job.status}`} />
            <span><strong>{job.name}</strong><small>{job.durationMs} мс · {job.processed.toLocaleString("ru-RU")} обработано</small></span>
          </div>
        ))}
        <Link href="/jobs" className="table-arrow" aria-label="Все фоновые задачи"><Icon name="arrow-right" width={17} height={17} /></Link>
      </section>
    </div>
  );
}
