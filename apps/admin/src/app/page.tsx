import Link from "next/link";
import { Badge, ButtonLink, PageHeader, SectionHeading } from "@/components/ui";
import { Icon } from "@/components/icon";
import { LocalDateTime } from "@/components/local-date-time";
import { getAdminApi } from "@/lib/admin-api";
import type { ResolutionCandidate } from "@/lib/admin-types";
import { formatContractPrice, formatNumber, formatVusdFromAtoms, translatedCadence, translatedMarketStatus } from "@/lib/format";
import { getAdminI18n } from "@/i18n/server";
import { localizedCategoryTitle, localizedEventTitle, localizedMarketTitle } from "@/lib/catalog-localization";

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
  const { locale, t } = await getAdminI18n();
  const data = await getAdminApi().getDashboard();

  return (
    <div className="page-stack">
      <PageHeader
        eyebrow={t("Операционный обзор")}
        title={t("Панель управления")}
        description={t("Актуальный снимок каталогов, расчётов и фоновых процессов.")}
        actions={
          <>
            <ButtonLink href="/audit" variant="secondary" icon="shield">{t("Системный журнал")}</ButtonLink>
            <ButtonLink href="/events/new" icon="plus">{t("Создать событие")}</ButtonLink>
          </>
        }
      />

      <section className="trust-ribbon" aria-label={t("Операционный пульс платформы")}>
        <div className="trust-ribbon__title">
          <span className="trust-ribbon__orb"><i /></span>
          <div>
            <strong>{t("Операционный пульс")}</strong>
            <span>{t("Текущий серверный снимок")}</span>
          </div>
        </div>
        <div className="trust-ribbon__signal">
          <span>{t("Сумма проводок")}</span>
          <strong>{formatVusdFromAtoms(data.platform.ledgerDriftAtoms, false, locale)}</strong>
        </div>
        <div className="trust-ribbon__signal">
          <span>{t("Задержка outbox")}</span>
          <strong>{formatNumber(data.platform.outboxLagSeconds, locale)} {t("сек")}</strong>
        </div>
        <div className="trust-ribbon__signal">
          <span>{t("Dead letter в outbox")}</span>
          <strong>{formatNumber(data.platform.outboxDeadLetters, locale)}</strong>
        </div>
        <div className="trust-ribbon__signal">
          <span>{t("Ждут решения")}</span>
          <strong>{formatNumber(data.resolutions.length, locale)}</strong>
        </div>
        <Link href="/jobs" className="trust-ribbon__link">{t("Диагностика")} <Icon name="arrow-right" width={15} height={15} /></Link>
      </section>

      <section className="metric-grid" aria-label={t("Ключевые показатели")}>
        {data.metrics.map((metric) => (
          <article className="metric-card" key={metric.label}>
            <div className="metric-card__header">
              <span>{t(metric.label)}</span>
              <Badge tone="neutral">{t("снимок")}</Badge>
            </div>
            <div className="metric-card__body">
              <div>
                <strong>{t(metric.value)}</strong>
                <div className={`metric-card__delta metric-card__delta--${metric.tone}`}>
                  {metric.delta.startsWith("+") ? <Icon name="arrow-up" width={13} height={13} /> : null}
                  {t(metric.delta)}
                </div>
                <small>{t(metric.detail)}</small>
              </div>
            </div>
          </article>
        ))}
      </section>

      <section>
        <SectionHeading title={t("Очереди внимания")} description={t("Приоритеты собраны по SLA и риску для расчётов")} />
        <div className="queue-grid">
          {data.queues.map((queue) => (
            <Link href={queue.href} className={`queue-card queue-card--${queue.tone}`} key={queue.id}>
              <span className="queue-card__icon">
                <Icon name={queue.id === "resolution" ? "flag" : queue.id === "users" ? "users" : queue.id === "jobs" ? "terminal" : "document"} width={20} height={20} />
              </span>
              <span className="queue-card__copy">
                <strong>{t(queue.title)}</strong>
                <small>{t(queue.description)}</small>
                <em>{translatedCadence(queue.sla, t)}</em>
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
              <h2>{t("Рынки в эфире")}</h2>
              <p>{t("Ликвидность, цены и открытые ордера")}</p>
            </div>
            <Link href="/events" className="text-link">{t("Все рынки")} <Icon name="arrow-right" width={15} height={15} /></Link>
          </div>
          <div className="table-scroll">
            <table className="data-table markets-table">
              <thead>
                <tr>
                  <th>{t("Рынок")}</th><th>{t("Цена")}</th><th>{t("Оборот")}</th><th>{t("Ордера")}</th><th>{t("Закрытие")}</th>
                  <th><span className="sr-only">{t("Открыть")}</span></th>
                </tr>
              </thead>
              <tbody>
                {data.liveMarkets.map((market) => {
                  const marketTitle = localizedMarketTitle(market, locale);
                  const eventTitle = localizedEventTitle({ title: market.eventTitle, markets: [market] }, locale);
                  const categoryTitle = localizedCategoryTitle(market.category, market.categorySlug, locale);
                  return <tr key={market.id}>
                    <td>
                      <Link className="market-cell" href={`/markets/${market.id}`}>
                        <span className={`category-mark category-mark--${market.categorySlug ?? "default"}`}>{categoryTitle.slice(0, 1)}</span>
                        <span>
                          <strong>{marketTitle}</strong>
                          <small>{eventTitle}</small>
                        </span>
                      </Link>
                    </td>
                    <td><div className="binary-price"><b>{t("Да {price}", { price: formatContractPrice(market.yesPrice, locale) })}</b><span>{t("Нет {price}", { price: formatContractPrice(market.noPrice, locale) })}</span></div></td>
                    <td><strong>{formatVusdFromAtoms(market.volumeAtoms, true, locale)}</strong></td>
                    <td>{market.openOrders}</td>
                    <td>
                      <Badge tone={translatedMarketStatus(market.status, t).tone} dot>{translatedMarketStatus(market.status, t).label}</Badge>
                      <small className="table-subline"><LocalDateTime value={market.closeAt} /></small>
                    </td>
                    <td><Link className="table-arrow" href={`/markets/${market.id}`} aria-label={t("Открыть монитор")}><Icon name="arrow-right" width={17} height={17} /></Link></td>
                  </tr>;
                })}
                {!data.liveMarkets.length ? <tr><td colSpan={6}><div className="table-empty"><strong>{t("Нет рынков в эфире")}</strong><span>{t("Опубликованные рынки появятся здесь после открытия торгов.")}</span></div></td></tr> : null}
              </tbody>
            </table>
          </div>
        </section>

        <section className="panel resolution-queue">
          <div className="panel__header panel__header--compact">
            <div>
              <h2>{t("Ждут решения")}</h2>
              <p>{t("Ручная проверка результата")}</p>
            </div>
            <Badge tone="warning">{data.resolutions.length}</Badge>
          </div>
          <div className="resolution-mini-list">
            {data.resolutions.map((resolution, index) => (
              <Link href={`/resolution?selected=${resolution.id}`} className="resolution-mini" key={resolution.id}>
                <span className={`outcome-badge outcome-badge--${resolutionTone(resolution)}`}>{resolutionLabel(resolution)}</span>
                <span>
                  <strong>{localizedMarketTitle({ title: resolution.marketTitle }, locale)}</strong>
                  <small>{resolution.sourceName}</small>
                  <em>{t("Экспозиция · {value}", { value: formatVusdFromAtoms(resolution.exposureAtoms, true, locale) })}</em>
                </span>
                <span className="resolution-mini__rank">0{index + 1}</span>
              </Link>
            ))}
            {!data.resolutions.length ? <div className="panel-empty"><strong>{t("Нет решений в очереди")}</strong><span>{t("Закрытые рынки, требующие проверки, появятся здесь.")}</span></div> : null}
          </div>
          <Link href="/resolution" className="panel__footer-link">{t("Открыть центр решений")} <Icon name="arrow-right" width={15} height={15} /></Link>
        </section>
      </div>

      <section className="panel jobs-strip">
        <div className="jobs-strip__intro">
          <span className="section-icon"><Icon name="terminal" width={20} height={20} /></span>
          <div><strong>{t("Фоновые процессы")}</strong><small>{t("Работают штатно: {healthy}/{total}", { healthy: data.jobs.filter((job) => job.status === "healthy").length, total: data.jobs.length })}</small></div>
        </div>
        {data.jobs.slice(0, 4).map((job) => (
          <div className="job-pulse" key={job.id}>
            <span className={`status-light status-light--${job.status}`} />
            <span><strong>{t(job.name)}</strong><small>{t("{duration} мс · обработано {processed}", { duration: formatNumber(job.durationMs, locale), processed: formatNumber(job.processed, locale) })}</small></span>
          </div>
        ))}
        <Link href="/jobs" className="table-arrow" aria-label={t("Все фоновые задачи")}><Icon name="arrow-right" width={17} height={17} /></Link>
      </section>
    </div>
  );
}
