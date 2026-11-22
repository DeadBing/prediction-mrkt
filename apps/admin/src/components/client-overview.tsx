import Link from "next/link";
import { getAdminI18n } from "@/i18n/server";
import { hasPermission } from "@/lib/auth-api";
import { getAdminSession, getClientData } from "@/lib/admin-api";
import { metricNames, queryString, statisticViews, type ClientDashboard, type ClientMetric, type ClientStatistics, type SearchValues } from "@/lib/client-operations";
import { formatNumber, formatVusdFromAtoms } from "@/lib/format";
import { Icon } from "./icon";
import { LocalDateTime } from "./local-date-time";
import { OperationFilters } from "./operations-workspace";
import { PageHeader } from "./ui";

export async function ClientMetricCards({ metrics }: { metrics: ClientMetric[] }) {
  const { t, locale } = await getAdminI18n();
  const session = await getAdminSession();
  return <div className="ops-metrics">{metrics.map(metric => {
    const suffix = metric.id.endsWith("Today") ? "Today" : metric.id.endsWith("30d") ? "30d" : metric.id.endsWith("7d") ? "7d" : "";
    const label = metricNames[metric.id] ?? metricNames[suffix ? metric.id.slice(0, -suffix.length) : metric.id] ?? metric.id;
    const destination = metric.href.split("/")[1];
    const permission = destination === "trading-fees" ? "platform.market-making" : destination === "statistics" ? "statistics.read" : destination === "users" && metric.href.startsWith("/users/support") ? "support.read" : `${destination}.read`;
    const linked = hasPermission(session, permission);
    const content = <><div><span>{t(label)}</span>{linked && <Icon name="arrow-right" width={16} height={16} />}</div>
      <strong className={metric.value != null && metric.value < 0 ? "ops-negative" : ""}>{metric.value == null ? "—" : metric.unit === "atoms" ? formatVusdFromAtoms(metric.value, false, locale) : formatNumber(metric.value, locale)}</strong>
      <small>{t(suffix === "Today" ? "Сегодня · UTC" : suffix === "7d" ? "За 7 дней" : suffix === "30d" ? "За 30 дней" : metric.id === "activeUsers" ? "Исполненные сделки" : metric.unit === "atoms" ? "VUSD" : "Пользователи и операции")}</small></>;
    return linked ? <Link className="ops-metric" href={metric.href} key={metric.id}>{content}</Link> : <article className="ops-metric" key={metric.id}>{content}</article>;
  })}</div>;
}
export async function ClientDashboardView() {
  const { t } = await getAdminI18n(); const data = await getClientData<ClientDashboard>("dashboard");
  const names: Record<string, string> = { users: "Пользователи", finance: "Финансы", trading: "Торговля", operations: "Операции" };
  return <><PageHeader eyebrow="PREMAREX / CONTROL ROOM" title={t("Панель управления")} description={t("Клиенты, деньги, торговля и задачи операторов в одном обзоре.")}
      actions={<Link className="button button--secondary" href="/statistics/general"><Icon name="activity" width={16} height={16} />{t("Статистика за период")}</Link>} />
    <div className="ops-overview-status"><span className="status-light status-light--healthy" /><span>{t("Серверный снимок")}</span><LocalDateTime value={data.observedAt} /><span className="ops-overview-status__right">{t("Активность: сделки за 30 дней")}</span></div>
    {data.groups.map((group, index) => <section className={`ops-kpi-group ops-kpi-group--${group.id}`} key={group.id}><div className="ops-section-heading"><span>0{index + 1}</span><h2>{t(names[group.id])}</h2></div><ClientMetricCards metrics={group.metrics} /></section>)}
    {!data.paymentsExecutionAvailable ? <p className="ops-notice"><Icon name="wallet" width={18} height={18} />{t("Платёжные показатели отражают только завершённые операции. Провайдер пока не подключён.")}</p> : null}</>;
}
export async function ClientStatisticsView({ view, values }: { view: string; values: SearchValues }) {
  const { t, locale } = await getAdminI18n(); const config = statisticViews[view];
  const data = await getClientData<ClientStatistics>("statistics", queryString(values));
  const metrics = config.metrics.map(id => data.metrics.find(m => m.id === id)).filter((m): m is ClientMetric => !!m);
  return <div className="page-stack"><PageHeader eyebrow={t("Статистика")} title={t(config.title)} description={t("Показатели за выбранный период и текущее состояние клиентских счетов.")} />
    <nav className="ops-tabs" aria-label={t("Статистика")}>{Object.entries(statisticViews).map(([key, value]) => <Link href={`/statistics/${key}`} key={key} aria-current={key === view ? "page" : undefined}>{t(value.title)}</Link>)}</nav>
    <section className="panel panel--flush"><OperationFilters key={JSON.stringify(values)} fields={config.filters} values={values} pathname={`/statistics/${view}`} /></section>
    <p className="ops-period">{t("Период")}: <LocalDateTime value={data.from} /> — <LocalDateTime value={data.to} /> · {t("Границы периода: начало включено, конец исключён.")}</p><ClientMetricCards metrics={metrics} />
    <p className="ops-notice">{t("Баланс, equity, верификация и открытые позиции показывают текущее состояние. Остальные показатели — за выбранный период.")}</p>
    {view === "pnl" ? <><p className="ops-notice">{t("P/L продаж и расчётов учитывается по фактической себестоимости. Комиссионный доход показан отдельно от финансового результата собственного Market Making.")}</p>{!data.pnlHistoryComplete ? <p className="ops-notice ops-notice--warning">{t("В выбранном периоде есть {count} операций без сохранённого P/L. Итоговые показатели скрыты, чтобы не выдавать неполную сумму за полную.", { count: data.unrecordedPnlMovements })}</p> : null}</> : null}
    {view === "payments" ? <><p className="ops-notice">{t("Платёжные показатели отражают только завершённые операции. Провайдер пока не подключён.")}</p><div className="ops-breakdowns">{[{ title: "Методы оплаты", rows: data.methods }, { title: "Страны", rows: data.countries }].map(({ title, rows }) => <section className="panel panel--flush" key={title}><div className="panel__header"><h2>{t(title)}</h2></div><div className="table-scroll"><table className="data-table"><thead><tr><th>{t(title)}</th><th>{t("Тип")}</th><th>{t("Транзакции")}</th><th>{t("Сумма")}</th></tr></thead><tbody>{rows.map((row, index) => <tr key={index}><td>{row.key ?? "—"}</td><td>{t(row.direction === "Deposit" ? "Депозиты" : "Выводы")}</td><td>{row.count}</td><td>{formatVusdFromAtoms(row.amountAtoms, false, locale)}</td></tr>)}{!rows.length ? <tr><td colSpan={4}><div className="table-empty">{t("Записи не найдены")}</div></td></tr> : null}</tbody></table></div></section>)}</div></> : null}
  </div>;
}
