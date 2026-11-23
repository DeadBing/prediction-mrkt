import { Icon } from "@/components/icon";
import { LocalDateTime } from "@/components/local-date-time";
import { Badge, PageHeader } from "@/components/ui";
import { getAdminApi } from "@/lib/admin-api";
import { getAdminI18n } from "@/i18n/server";
import { localeTag } from "@/i18n/core";
import { formatNumber } from "@/lib/format";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("Журнал аудита") };
}
export const dynamic = "force-dynamic";

const deliveryResult = {
  success: { tone: "positive" as const, label: "Доставлено" },
  pending: { tone: "neutral" as const, label: "Ожидает" },
  retrying: { tone: "warning" as const, label: "Повтор" },
  dead_letter: { tone: "danger" as const, label: "Dead letter" },
};

export default async function AuditPage({ searchParams }: { searchParams: Promise<{ q?: string }> }) {
  const { locale, t } = await getAdminI18n();
  const entries = await getAdminApi().getAudit();
  const query = (await searchParams).q?.trim().toLocaleLowerCase(localeTag(locale)) ?? "";
  const visibleEntries = entries.filter((entry) => !query || `${entry.action} ${entry.entity} ${entry.entityId} ${entry.requestId} ${entry.detail}`.toLocaleLowerCase(localeTag(locale)).includes(query));
  const latest = entries[0];

  return (
    <div className="page-stack">
      <PageHeader eyebrow={t("Контур доставки")} title={t("Журнал системных событий")} description={t("Снимок outbox-событий и результатов их доставки. Полноценный WORM-аудит — за пределами MVP.")} />
      <section className="audit-integrity">
        <span className="audit-seal"><Icon name="shield" width={23} height={23} /></span>
        <div><Badge tone="info" dot>PostgreSQL outbox</Badge><strong>{t("Последние записи · {count}", { count: formatNumber(entries.length, locale) })}</strong><small>{t("Это операционный журнал, не криптографическая цепочка.")}</small></div>
        <dl><div><dt>{t("Последняя запись")}</dt><dd>{latest ? latest.id.slice(0, 12) : "—"}</dd></div><div><dt>{t("Время")}</dt><dd>{latest ? <LocalDateTime value={latest.at} /> : "—"}</dd></div><div><dt>{t("Хранение")}</dt><dd>{t("Не настроен")}</dd></div></dl>
      </section>
      <section className="panel panel--flush">
        <div className="list-toolbar audit-toolbar"><form className="compact-search" action="/admin/audit"><button className="compact-search__submit" type="submit" aria-label={t("Искать")}><Icon name="search" width={16} height={16} /></button><input name="q" defaultValue={query} aria-label={t("Поиск системных событий")} placeholder={t("Действие, entity или request ID · Enter")} /></form></div>
        <div className="table-scroll"><table className="data-table audit-table"><thead><tr><th>{t("Время")}</th><th>{t("Актор")}</th><th>{t("Действие")}</th><th>{t("Сущность")}</th><th>{t("Детали")}</th><th>Request ID</th><th>{t("Канал")}</th><th>{t("Результат")}</th></tr></thead><tbody>{visibleEntries.map((entry) => <tr key={entry.id}><td><strong><LocalDateTime value={entry.at} /></strong><small className="table-subline">{entry.id}</small></td><td><div className={`actor-cell actor-cell--${entry.actorType}`}><span>{entry.actorType === "admin" || entry.actorType === "client" ? entry.actor.slice(0,2).toUpperCase() : <Icon name={entry.actorType === "mm" ? "zap" : "terminal"} width={14} height={14} />}</span><strong>{entry.actor}</strong></div></td><td><code className="action-code">{entry.action}</code></td><td><strong>{entry.entity}</strong><small className="table-subline">{entry.entityId}</small></td><td className="audit-detail">{t(entry.detail)}</td><td><code>{entry.requestId}</code></td><td>{entry.ip}</td><td><Badge tone={deliveryResult[entry.result].tone}>{t(deliveryResult[entry.result].label)}</Badge></td></tr>)}{!visibleEntries.length ? <tr><td colSpan={8}><div className="table-empty"><strong>{t("Системные события не найдены")}</strong><span>{t("Измените поисковый запрос.")}</span></div></td></tr> : null}</tbody></table></div>
        <div className="table-footer"><span>{t("Показано {visible} из {total} последних записей · время браузера", { visible: formatNumber(visibleEntries.length, locale), total: formatNumber(entries.length, locale) })}</span></div>
      </section>
    </div>
  );
}
import type { Metadata } from "next";
