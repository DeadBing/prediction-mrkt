import Link from "next/link";
import { Icon } from "@/components/icon";
import { RefreshButton } from "@/components/refresh-button";
import { LocalDateTime } from "@/components/local-date-time";
import { Badge, PageHeader } from "@/components/ui";
import { getAdminApi } from "@/lib/admin-api";
import { formatNumber, translatedCadence, translatedJobGroup } from "@/lib/format";
import { getAdminI18n } from "@/i18n/server";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("Фоновые задачи") };
}
export const dynamic = "force-dynamic";

const jobStatus = {
  healthy: { label: "Работает", tone: "positive" as const },
  warning: { label: "Внимание", tone: "warning" as const },
  failed: { label: "Ошибка", tone: "danger" as const },
  paused: { label: "Пауза", tone: "neutral" as const },
  disabled: { label: "Отключён на запуске", tone: "neutral" as const },
  idle: { label: "Нет включённых рынков", tone: "neutral" as const },
  stale: { label: "Нет свежего подтверждения Worker", tone: "warning" as const },
  error: { label: "Ошибка котирования", tone: "danger" as const },
};

export default async function JobsPage() {
  const { locale, t } = await getAdminI18n();
  const jobs = await getAdminApi().getJobs();
  const football = jobs.some(job => job.id === "football-odds") ? await getAdminApi().getFootballOdds({ limit: 50 }) : null;
  const healthy = jobs.filter((job) => job.status === "healthy").length;
  const failures = jobs.reduce((sum, job) => sum + job.failed, 0);
  const outbox = jobs.find((job) => job.id === "realtime-outbox");
  const settlement = jobs.find((job) => job.id === "settlement");
  const overall = jobs.some((job) => job.status === "failed" || job.status === "error") ? "Есть ошибки" : jobs.some((job) => job.status === "warning" || job.status === "stale") ? "Требует внимания" : "Стабильно";

  return (
    <div className="page-stack">
      <PageHeader eyebrow={t("Операции")} title={t("Фоновые задачи")} description={t("Наблюдение за доставкой событий, lifecycle, settlement и сверкой данных.")} actions={<RefreshButton />} />
      <section className="jobs-health-hero">
        <div className="jobs-health-score"><span><Icon name="activity" width={24} height={24} /></span><div><small>{t("Общее состояние")}</small><strong>{t(overall)}</strong><p>{t("Процессы без предупреждений · {healthy}/{total}", { healthy: formatNumber(healthy, locale), total: formatNumber(jobs.length, locale) })}</p></div></div>
        <div><span>{t("Очередь outbox")}</span><strong>{formatNumber(outbox?.processed ?? 0, locale)}</strong><small>{outbox ? <>{t("снимок {date}", { date: "" })}<LocalDateTime value={outbox.lastRunAt} /></> : t("метрика недоступна")}</small></div>
        <div><span>{t("Очередь расчёта")}</span><strong>{formatNumber(settlement?.processed ?? 0, locale)}</strong><small>{settlement ? translatedCadence(settlement.cadence, t) : t("метрика недоступна")}</small></div>
        <div><span>{t("Текущие ошибки")}</span><strong>{formatNumber(failures, locale)}</strong><small>{t("по серверному снимку задач")}</small></div>
      </section>
      <div className="job-card-grid">
        {jobs.map((job) => <article className={`job-card job-card--${job.status}`} key={job.id}><div className="job-card__head"><span className="section-icon"><Icon name={job.group === "Integrity" ? "shield" : job.group === "Storage" ? "archive" : job.group === "Outbox" ? "activity" : "terminal"} width={18} height={18} /></span><div><small>{translatedJobGroup(job.group, t)}</small><strong>{t(job.name)}</strong></div><Badge tone={jobStatus[job.status].tone} dot>{t(jobStatus[job.status].label)}</Badge></div><div className="job-card__stats"><div><span>{t("Последний запуск")}</span><strong><LocalDateTime value={job.lastRunAt} /></strong></div><div><span>{t("Длительность")}</span><strong>{formatNumber(job.durationMs, locale)} {t("мс")}</strong></div><div><span>{t("Обработано / очередь")}</span><strong>{formatNumber(job.processed, locale)}</strong></div></div><div className="job-card__footer"><span><Icon name="clock" width={14} height={14} /> {translatedCadence(job.cadence, t)}</span><span>{t("Следующий")} · <LocalDateTime value={job.nextRunAt} /></span></div>{job.failed ? <div className="job-card__alert"><Icon name="flag" width={15} height={15} /><span><strong>{t("Не обработано · {count}", { count: formatNumber(job.failed, locale) })}</strong><small>{t("Повтор по расписанию · {cadence}", { cadence: translatedCadence(job.cadence, t) })}</small></span></div> : null}</article>)}
      </div>
      {football && <section className="panel"><div className="panel__header"><h2>{t("Футбольные матчи")}</h2>
        <span>{t("Остаток квоты")}: {football.credits?.creditsRemaining ?? "—"}</span></div>
        {football.matches.filter(match => match.markets.length).map(match => <div className="ops-actions" key={match.id}>
          <LocalDateTime value={match.commenceTime} /> <Link href={`/markets/${match.markets[0].marketId}`}>{match.homeTeam} — {match.awayTeam}</Link>
        </div>)}</section>}
    </div>
  );
}
import type { Metadata } from "next";
