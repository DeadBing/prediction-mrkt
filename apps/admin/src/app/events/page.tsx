import type { Metadata } from "next";
import Link from "next/link";
import { CategoryManager } from "@/components/category-manager";
import { Icon } from "@/components/icon";
import { LocalDateTime } from "@/components/local-date-time";
import { Badge, ButtonLink, PageHeader, Stat } from "@/components/ui";
import { getAdminApi, isAdminMockMode } from "@/lib/admin-api";
import { formatNumber, formatVusdFromAtoms, translatedEventStatus } from "@/lib/format";
import { getAdminI18n } from "@/i18n/server";
import { localeTag } from "@/i18n/core";
import {
  ADMIN_EVENT_TYPES,
  adminEventTypeLabel,
  isAdminEventType,
  catalogPathLabel,
  localizedCategoryTitle,
  localizedEventTitle,
} from "@/lib/catalog-localization";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("События и рынки") };
}
export const dynamic = "force-dynamic";

const statusTabs = [
  { value: "all", label: "Все" },
  { value: "live", label: "В эфире" },
  { value: "scheduled", label: "Запланированы" },
  { value: "draft", label: "Черновики" },
  { value: "finished", label: "Завершены" },
] as const;

function catalogHref(status: string, type: string, search: string) {
  const params = new URLSearchParams();
  if (status !== "all") params.set("status", status);
  if (type !== "all") params.set("type", type);
  if (search) params.set("q", search);
  const query = params.toString();
  return query ? `?${query}` : "?";
}

export default async function EventsPage({ searchParams }: { searchParams: Promise<{ status?: string; type?: string; q?: string }> }) {
  const { locale, t } = await getAdminI18n();
  const query = await searchParams;
  const activeStatus = statusTabs.some((tab) => tab.value === query.status) ? query.status! : "all";
  const activeType = isAdminEventType(query.type) ? query.type : "all";
  const adminApi = getAdminApi();
  const events = await adminApi.getEvents({ type: activeType });
  const categories = await adminApi.getCategories().catch(() => []);
  const search = query.q?.trim() ?? "";
  const searchNeedle = search.toLocaleLowerCase(localeTag(locale));
  const live = events.filter((event) => event.status === "live");
  const drafts = events.filter((event) => event.status === "draft");
  const visibleEvents = events.filter((event) =>
    (activeStatus === "all" || event.status === activeStatus) &&
    (!searchNeedle || `${event.title} ${localizedEventTitle(event, locale)} ${event.id} ${event.category} ${event.subcategory ?? ""} ${localizedCategoryTitle(event.category, event.categorySlug, locale)}`.toLocaleLowerCase(localeTag(locale)).includes(searchNeedle)));

  return (
    <div className="page-stack">
      <PageHeader
        eyebrow={t("Каталог")}
        title={t("События и рынки")}
        description={t("Конструируйте события, фиксируйте правила и управляйте жизненным циклом рынков.")}
        actions={<ButtonLink href="/events/new" icon="plus">{t("Новое событие")}</ButtonLink>}
      />

      <div className="summary-row">
        <Stat label={t("Всего событий")} value={formatNumber(events.length, locale)} hint={t("в текущем каталоге")} />
        <Stat label={t("В эфире")} value={formatNumber(live.length, locale)} hint={t("Активные рынки · {count}", { count: formatNumber(live.reduce((sum, event) => sum + event.liveMarketsCount, 0), locale) })} tone="positive" />
        <Stat label={t("Черновики")} value={formatNumber(drafts.length, locale)} hint={t("Требуют ревью правил")} tone="warning" />
        <Stat label={t("Оборот каталога")} value={formatVusdFromAtoms(events.reduce((sum, event) => sum + event.volumeAtoms, 0), true, locale)} hint={t("за всё время")} tone="info" />
      </div>

      <CategoryManager initialCategories={categories} mockMode={isAdminMockMode()} />

      <section className="panel panel--flush">
        <div className="list-toolbar">
          <div className="list-toolbar__filters">
            <div className="segmented-control" aria-label={t("Статус события")}>
              {statusTabs.map((tab) => <a className={activeStatus === tab.value ? "segmented-control__active" : ""} href={catalogHref(tab.value, activeType, search)} key={tab.value}>{t(tab.label)} <b>{formatNumber(tab.value === "all" ? events.length : events.filter((event) => event.status === tab.value).length, locale)}</b></a>)}
            </div>
            <div className="segmented-control" aria-label={t("Тип события")}>
              <a className={activeType === "all" ? "segmented-control__active" : ""} href={catalogHref(activeStatus, "all", search)}>{t("Все типы")}</a>
              {ADMIN_EVENT_TYPES.map((type) => <a className={activeType === type ? "segmented-control__active" : ""} href={catalogHref(activeStatus, type, search)} key={type}>{t(adminEventTypeLabel[type])}</a>)}
            </div>
          </div>
          <div className="toolbar-actions">
            <form className="compact-search" action="/admin/events">
              <Icon name="search" width={16} height={16} />
              <input type="hidden" name="status" value={activeStatus} />
              {activeType !== "all" ? <input type="hidden" name="type" value={activeType} /> : null}
              <input name="q" defaultValue={query.q ?? ""} aria-label={t("Поиск событий")} placeholder={t("Название или ID · Enter")} />
            </form>
          </div>
        </div>
        <div className="table-scroll">
          <table className="data-table events-table">
            <thead>
              <tr>
                <th>{t("Событие")}</th><th>{t("Статус")}</th><th>{t("Рынки")}</th><th>{t("Оборот")}</th><th>{t("Старт")}</th><th>{t("Ответственный")}</th>
                <th><span className="sr-only">{t("Действия")}</span></th>
              </tr>
            </thead>
            <tbody>
              {visibleEvents.map((event) => {
                const displayTitle = localizedEventTitle(event, locale);
                const displayCategory = catalogPathLabel(event.category, event.categorySlug, event.subcategory, event.subcategorySlug, locale);
                return <tr key={event.id}>
                  <td>
                    <div className="event-title-cell">
                      <span className={`category-mark category-mark--${event.categorySlug ?? "default"}`}>{displayCategory.slice(0, 1)}</span>
                      <span><strong><Link href={`/events/${event.id}`}>{displayTitle}</Link></strong><small>{displayCategory} · {event.id}</small></span>
                    </div>
                  </td>
                  <td><Badge tone={translatedEventStatus(event.status, t).tone} dot>{translatedEventStatus(event.status, t).label}</Badge></td>
                  <td><strong>{formatNumber(event.marketsCount, locale)}</strong><small className="table-subline">{event.liveMarketsCount ? t("Торгуются · {count}", { count: formatNumber(event.liveMarketsCount, locale) }) : t("Нет активных рынков")}</small><Link className="text-link" href={`/events/${event.id}`}>{t("Открыть все рынки")} <Icon name="arrow-right" width={14} height={14} /></Link></td>
                  <td><strong>{event.volumeAtoms ? formatVusdFromAtoms(event.volumeAtoms, true, locale) : "—"}</strong></td>
                  <td><LocalDateTime value={event.startsAt} /></td>
                  <td><div className="owner-cell"><span>{event.owner.slice(0, 2).toUpperCase()}</span>{t(event.owner)}</div></td>
                  <td><Link className="table-arrow" href={`/events/${event.id}`} aria-label={t("Открыть событие")}><Icon name="arrow-right" width={17} height={17} /></Link></td>
                </tr>
              })}
              {!visibleEvents.length ? <tr><td colSpan={7}><div className="table-empty"><strong>{t("События не найдены")}</strong><span>{t("Измените статус, тип или поисковый запрос.")}</span></div></td></tr> : null}
            </tbody>
          </table>
        </div>
        <div className="table-footer"><span>{t("Показано {visible} из {total}", { visible: formatNumber(visibleEvents.length, locale), total: formatNumber(events.length, locale) })}</span></div>
      </section>
    </div>
  );
}
