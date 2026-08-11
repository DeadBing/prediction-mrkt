import { Icon } from "@/components/icon";
import { LocalDateTime } from "@/components/local-date-time";
import { Badge, PageHeader } from "@/components/ui";
import { getAdminApi } from "@/lib/admin-api";

export const metadata = { title: "Журнал аудита" };
export const dynamic = "force-dynamic";

const deliveryResult = {
  success: { tone: "positive" as const, label: "Доставлено" },
  pending: { tone: "neutral" as const, label: "Ожидает" },
  retrying: { tone: "warning" as const, label: "Повтор" },
  dead_letter: { tone: "danger" as const, label: "Dead letter" },
};

export default async function AuditPage({ searchParams }: { searchParams: Promise<{ q?: string }> }) {
  const entries = await getAdminApi().getAudit();
  const query = (await searchParams).q?.trim().toLocaleLowerCase("ru-RU") ?? "";
  const visibleEntries = entries.filter((entry) => !query || `${entry.action} ${entry.entity} ${entry.entityId} ${entry.requestId} ${entry.detail}`.toLocaleLowerCase("ru-RU").includes(query));
  const latest = entries[0];

  return (
    <div className="page-stack">
      <PageHeader eyebrow="Контур доставки" title="Журнал системных событий" description="Снимок outbox-событий и результатов их доставки. Полноценный WORM-аудит — за пределами MVP." />
      <section className="audit-integrity">
        <span className="audit-seal"><Icon name="shield" width={23} height={23} /></span>
        <div><Badge tone="info" dot>PostgreSQL outbox</Badge><strong>{entries.length.toLocaleString("ru-RU")} последних записей</strong><small>Это операционный журнал, не криптографическая цепочка.</small></div>
        <dl><div><dt>Последняя запись</dt><dd>{latest ? latest.id.slice(0, 12) : "—"}</dd></div><div><dt>Время</dt><dd>{latest ? <LocalDateTime value={latest.at} /> : "—"}</dd></div><div><dt>Retention</dt><dd>Не настроен</dd></div></dl>
      </section>
      <section className="panel panel--flush">
        <div className="list-toolbar audit-toolbar"><form className="compact-search" action="/admin/audit"><Icon name="search" width={16} height={16} /><input name="q" defaultValue={query} aria-label="Поиск системных событий" placeholder="Действие, entity или request ID · Enter" /></form></div>
        <div className="table-scroll"><table className="data-table audit-table"><thead><tr><th>Время</th><th>Актор</th><th>Действие</th><th>Сущность</th><th>Детали</th><th>Request ID</th><th>Канал</th><th>Результат</th></tr></thead><tbody>{visibleEntries.map((entry) => <tr key={entry.id}><td><strong><LocalDateTime value={entry.at} /></strong><small className="table-subline">{entry.id}</small></td><td><div className={`actor-cell actor-cell--${entry.actorType}`}><span>{entry.actorType === "admin" ? entry.actor.slice(0,2).toUpperCase() : <Icon name={entry.actorType === "mm" ? "zap" : "terminal"} width={14} height={14} />}</span><strong>{entry.actor}</strong></div></td><td><code className="action-code">{entry.action}</code></td><td><strong>{entry.entity}</strong><small className="table-subline">{entry.entityId}</small></td><td className="audit-detail">{entry.detail}</td><td><code>{entry.requestId}</code></td><td>{entry.ip}</td><td><Badge tone={deliveryResult[entry.result].tone}>{deliveryResult[entry.result].label}</Badge></td></tr>)}</tbody></table></div>
        <div className="table-footer"><span>Показано {visibleEntries.length} из {entries.length} последних записей · время браузера</span></div>
      </section>
    </div>
  );
}
