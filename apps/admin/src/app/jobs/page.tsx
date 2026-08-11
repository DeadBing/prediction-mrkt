import { Icon } from "@/components/icon";
import { LocalDateTime } from "@/components/local-date-time";
import { Badge, PageHeader } from "@/components/ui";
import { getAdminApi } from "@/lib/admin-api";
import { formatNumber } from "@/lib/format";

export const metadata = { title: "Фоновые задачи" };
export const dynamic = "force-dynamic";

const jobStatus = {
  healthy: { label: "Работает", tone: "positive" as const },
  warning: { label: "Внимание", tone: "warning" as const },
  failed: { label: "Ошибка", tone: "danger" as const },
  paused: { label: "Пауза", tone: "neutral" as const },
};

export default async function JobsPage() {
  const jobs = await getAdminApi().getJobs();
  const healthy = jobs.filter((job) => job.status === "healthy").length;
  const failures = jobs.reduce((sum, job) => sum + job.failed, 0);
  const outbox = jobs.find((job) => job.id === "realtime-outbox");
  const settlement = jobs.find((job) => job.id === "settlement");
  const overall = jobs.some((job) => job.status === "failed") ? "Есть ошибки" : jobs.some((job) => job.status === "warning") ? "Требует внимания" : "Стабильно";

  return (
    <div className="page-stack">
      <PageHeader eyebrow="Операции" title="Фоновые задачи" description="Наблюдение за доставкой событий, lifecycle, settlement и сверкой данных." actions={<a className="button button--secondary" href="/admin/jobs"><Icon name="refresh" width={16} height={16} /> Обновить</a>} />
      <section className="jobs-health-hero">
        <div className="jobs-health-score"><span><Icon name="activity" width={24} height={24} /></span><div><small>Общее состояние</small><strong>{overall}</strong><p>{healthy} из {jobs.length} процессов без предупреждений</p></div></div>
        <div><span>Outbox backlog</span><strong>{formatNumber(outbox?.processed ?? 0)}</strong><small>{outbox ? <>снимок <LocalDateTime value={outbox.lastRunAt} /></> : "метрика недоступна"}</small></div>
        <div><span>Settlement queue</span><strong>{formatNumber(settlement?.processed ?? 0)}</strong><small>{settlement?.cadence ?? "метрика недоступна"}</small></div>
        <div><span>Текущие ошибки</span><strong>{formatNumber(failures)}</strong><small>по серверному снимку задач</small></div>
      </section>
      <div className="job-card-grid">
        {jobs.map((job) => <article className={`job-card job-card--${job.status}`} key={job.id}><div className="job-card__head"><span className="section-icon"><Icon name={job.group === "Integrity" ? "shield" : job.group === "Storage" ? "archive" : job.group === "Outbox" ? "activity" : "terminal"} width={18} height={18} /></span><div><small>{job.group}</small><strong>{job.name}</strong></div><Badge tone={jobStatus[job.status].tone} dot>{jobStatus[job.status].label}</Badge></div><div className="job-card__stats"><div><span>Последний запуск</span><strong><LocalDateTime value={job.lastRunAt} /></strong></div><div><span>Длительность</span><strong>{job.durationMs.toLocaleString("ru-RU")} мс</strong></div><div><span>Обработано / очередь</span><strong>{formatNumber(job.processed)}</strong></div></div><div className="job-card__footer"><span><Icon name="clock" width={14} height={14} /> {job.cadence}</span><span>Следующий · <LocalDateTime value={job.nextRunAt} /></span></div>{job.failed ? <div className="job-card__alert"><Icon name="flag" width={15} height={15} /><span><strong>{job.failed} элемент не обработан</strong><small>Повтор — по расписанию «{job.cadence}»</small></span></div> : null}</article>)}
      </div>
    </div>
  );
}
