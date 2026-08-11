import { Icon } from "@/components/icon";
import { LocalDateTime } from "@/components/local-date-time";
import { Badge, ButtonLink, PageHeader, Stat } from "@/components/ui";
import { getAdminApi } from "@/lib/admin-api";
import { eventStatus, formatVusdFromAtoms } from "@/lib/format";

export const metadata = { title: "События и рынки" };
export const dynamic = "force-dynamic";

const statusTabs = [
  { value: "all", label: "Все" },
  { value: "live", label: "В эфире" },
  { value: "scheduled", label: "Запланированы" },
  { value: "draft", label: "Черновики" },
  { value: "finished", label: "Завершены" },
] as const;

export default async function EventsPage({ searchParams }: { searchParams: Promise<{ status?: string; q?: string }> }) {
  const events = await getAdminApi().getEvents();
  const query = await searchParams;
  const activeStatus = statusTabs.some((tab) => tab.value === query.status) ? query.status! : "all";
  const search = query.q?.trim().toLocaleLowerCase("ru-RU") ?? "";
  const live = events.filter((event) => event.status === "live");
  const drafts = events.filter((event) => event.status === "draft");
  const visibleEvents = events.filter((event) =>
    (activeStatus === "all" || event.status === activeStatus) &&
    (!search || `${event.title} ${event.id} ${event.category}`.toLocaleLowerCase("ru-RU").includes(search)));

  return (
    <div className="page-stack">
      <PageHeader
        eyebrow="Каталог"
        title="События и рынки"
        description="Конструируйте события, фиксируйте правила и управляйте жизненным циклом рынков."
        actions={<ButtonLink href="/events/new" icon="plus">Новое событие</ButtonLink>}
      />

      <div className="summary-row">
        <Stat label="Всего событий" value={String(events.length)} hint="в текущем каталоге" />
        <Stat label="В эфире" value={String(live.length)} hint={`${live.reduce((sum, event) => sum + event.liveMarketsCount, 0)} активных рынков`} tone="positive" />
        <Stat label="Черновики" value={String(drafts.length)} hint="1 требует ревью правил" tone="warning" />
        <Stat label="Оборот каталога" value={formatVusdFromAtoms(events.reduce((sum, event) => sum + event.volumeAtoms, 0), true)} hint="за всё время" tone="info" />
      </div>

      <section className="panel panel--flush">
        <div className="list-toolbar">
          <div className="segmented-control" aria-label="Статус события">
            {statusTabs.map((tab) => <a className={activeStatus === tab.value ? "segmented-control__active" : ""} href={`?status=${tab.value}${search ? `&q=${encodeURIComponent(search)}` : ""}`} key={tab.value}>{tab.label} <b>{tab.value === "all" ? events.length : events.filter((event) => event.status === tab.value).length}</b></a>)}
          </div>
          <div className="toolbar-actions">
            <form className="compact-search" action="/admin/events">
              <Icon name="search" width={16} height={16} />
              <input type="hidden" name="status" value={activeStatus} />
              <input name="q" defaultValue={query.q ?? ""} aria-label="Поиск событий" placeholder="Название или ID · Enter" />
            </form>
          </div>
        </div>
        <div className="table-scroll">
          <table className="data-table events-table">
            <thead>
              <tr>
                <th>Событие</th>
                <th>Статус</th>
                <th>Рынки</th>
                <th>Оборот</th>
                <th>Старт</th>
                <th>Ответственный</th>
                <th><span className="sr-only">Действия</span></th>
              </tr>
            </thead>
            <tbody>
              {visibleEvents.map((event) => (
                <tr key={event.id}>
                  <td>
                    <div className="event-title-cell">
                      <span className={`category-mark category-mark--${event.category.toLowerCase()}`}>{event.category.slice(0, 1)}</span>
                      <span><strong>{event.title}</strong><small>{event.category} · {event.id}</small></span>
                    </div>
                  </td>
                  <td><Badge tone={eventStatus[event.status].tone} dot>{eventStatus[event.status].label}</Badge></td>
                  <td><strong>{event.marketsCount}</strong><small className="table-subline">{event.liveMarketsCount ? `${event.liveMarketsCount} торгуются` : "нет активных"}</small>{event.markets?.length ? <span className="event-market-links">{event.markets.slice(0, 3).map((market) => <a href={`/admin/markets/${market.id}`} title={market.title} key={market.id}>#{market.id.slice(0, 8)}</a>)}</span> : null}</td>
                  <td><strong>{event.volumeAtoms ? formatVusdFromAtoms(event.volumeAtoms, true) : "—"}</strong></td>
                  <td><LocalDateTime value={event.startsAt} /></td>
                  <td><div className="owner-cell"><span>{event.owner.slice(0, 2).toUpperCase()}</span>{event.owner}</div></td>
                  <td>{event.markets?.[0] ? <a className="table-arrow" href={`/admin/markets/${event.markets[0].id}`} aria-label="Открыть монитор первого рынка"><Icon name="arrow-right" width={17} height={17} /></a> : <span className="muted-value">—</span>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <div className="table-footer"><span>Показано {visibleEvents.length} из {events.length}</span></div>
      </section>
    </div>
  );
}
