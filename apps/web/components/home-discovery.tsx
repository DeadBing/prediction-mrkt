"use client";

import { Activity, ArrowDownUp, Bitcoin, ChartNoAxesCombined, ChevronDown, CloudSun, Globe2, LayoutGrid, Leaf, Search, Trophy, X } from "lucide-react";
import { useMemo, useState, type ReactNode } from "react";
import { buildDiscoveryCards } from "@/lib/discovery-grouping";
import { localizedCategoryLabel } from "@/lib/category-copy";
import { discoveryLocation, selectFilteredDiscoveryCards, type DiscoveryFilters } from "@/lib/home-discovery";
import { homeDiscoveryCopy } from "@/lib/home-discovery-copy";
import type { Category, DiscoveryEvent, MarketSummary } from "@/lib/types";
import { useI18n } from "./i18n-provider";
import { EventCard } from "./event-card";
import { MarketCard } from "./market-card";
import { useHourlyReference } from "./use-hourly-reference";

const initialFilters: DiscoveryFilters = { category: "all", family: "all", location: "all", query: "", sort: "recommended" };
const categoryIcons = { all: LayoutGrid, crypto: Bitcoin, forex: ArrowDownUp, economy: ChartNoAxesCombined, natural: Leaf, sports: Trophy };
const cardPageSize = 100;

export function HomeDiscovery({ categories, markets, events, liveMode, children }: {
  categories: Category[];
  markets: MarketSummary[];
  events: DiscoveryEvent[];
  /** True against the live API: Forex reference quotes come from the backend only then. */
  liveMode: boolean;
  children?: ReactNode;
}) {
  const { locale, localeTag, t } = useI18n();
  const heading = homeDiscoveryCopy(locale);
  const [filters, setFilters] = useState(initialFilters);
  const [visibleCount, setVisibleCount] = useState(cardPageSize);
  const { category, family, location, query, sort } = filters;
  const changeSection = (nextCategory: string, nextFamily: DiscoveryFilters["family"] = "all") =>
    setFilters((current) => ({ ...current, category: nextCategory, family: nextFamily, location: "all" }));
  const reset = () => setFilters(initialFilters);
  const cards = useMemo(() => selectFilteredDiscoveryCards(markets, events, filters, locale), [events, filters, locale, markets]);
  const visibleCards = useMemo(() => cards.slice(0, visibleCount), [cards, visibleCount]);
  const chartMarkets = useMemo(() => visibleCards.flatMap((card) => card.kind === "market" ? [card.market] : []), [visibleCards]);
  const references = useHourlyReference(chartMarkets, { liveMode });
  const countCards = (items: MarketSummary[]) => buildDiscoveryCards(items, events).length.toLocaleString(localeTag);
  const sections = categories.some((item) => item.slug === "all") ? categories : [{ id: "all", slug: "all", label: t("Все рынки", "All markets"), count: 0 }, ...categories];
  const families = [
    { value: "natural_weather" as const, label: t("Погода", "Weather"), icon: CloudSun },
    { value: "natural_earthquake" as const, label: t("Землетрясения", "Earthquakes"), icon: Activity },
  ];
  const locations = useMemo(() => {
    const values = markets
      .filter((market) => market.category === category && (family === "all" || market.kind === family))
      .map((market) => discoveryLocation(market, locale))
      .filter((value) => value !== null);
    return [...new Map(values.map((value) => [value.value, value])).values()].sort((a, b) => a.label.localeCompare(b.label, locale));
  }, [category, family, locale, markets]);
  const categoryLabel = category === "all" ? t("Все рынки", "All markets") : localizedCategoryLabel(category, locale, categories.find((item) => item.slug === category)?.label);
  const familyLabel = families.find((item) => item.value === family)?.label;
  const title = familyLabel ?? (category === "all" ? heading.title : categoryLabel);
  const descriptions: Record<string, string> = {
    all: t("Выберите событие. Оцените вероятность. Найдите свой рынок.", "Choose an event. Weigh the odds. Find your market."),
    crypto: t("Движение криптовалют — один час, два исхода.", "Crypto price moves. One hour, two outcomes."),
    forex: t("Валютные пары и CFD: прогнозы движения цены.", "Currency pairs and CFDs: predict the next price move."),
    economy: t("Инфляция, ставки и ключевые экономические публикации.", "Inflation, rates and key economic releases."),
    natural: t("Температура в городах и сейсмическая активность стран.", "City temperatures and earthquake activity around the world."),
    natural_weather: t("Максимальная и минимальная температура в городах мира.", "Daily highs and lows in cities around the world."),
    natural_earthquake: t("Магнитуда и количество землетрясений за месяц.", "Monthly earthquake magnitude and event counts."),
    sports: t("Победитель ближайших футбольных матчей: хозяева, ничья или гости.", "Match winner for upcoming football fixtures: home, draw or away."),
  };
  const hasFilters = category !== "all" || query !== "" || sort !== "recommended";

  const sortOptions = [
    ["recommended", t("Рекомендуемые", "Recommended")],
    ["volume", t("По объёму торгов", "Trading volume")],
    ["closing", t("Скоро закроются", "Closing soon")],
  ] as const;
  const locationLabel = category === "sports" ? t("Лига", "League") : family === "natural_weather" ? t("Город", "City") : category === "natural" && family === "all" ? t("Место", "Location") : t("Страна", "Country");
  const showSubrow = category === "natural" || locations.length > 0 || hasFilters;

  return (
    <section className="discovery-section" aria-labelledby="discovery-title">
      <div className="discovery-heading">
        <div className="discovery-title-row"><h2 id="discovery-title">{title}</h2><span className="discovery-result-count" role="status">{t("Найдено", "Found")}: {cards.length.toLocaleString(localeTag)}</span></div>
        <p>{descriptions[family !== "all" ? family : category]}</p>
      </div>

      <div className="discovery-toolbar">
        <nav className="discovery-chips" aria-label={t("Разделы рынков", "Market categories")}>
          {sections.map((item) => {
            const Icon = categoryIcons[item.slug as keyof typeof categoryIcons] ?? Globe2;
            const selected = category === item.slug;
            return (
              <button type="button" key={item.id} className={selected ? "active" : undefined} aria-pressed={selected} onClick={() => changeSection(item.slug)}>
                <Icon size={16} aria-hidden="true" />
                <span>{item.slug === "all" ? t("Все рынки", "All markets") : localizedCategoryLabel(item.slug, locale, item.label)}</span>
                <small>{countCards(markets.filter((market) => item.slug === "all" || market.category === item.slug))}</small>
              </button>
            );
          })}
        </nav>
        <div className="discovery-toolbar-tools">
          <label className="market-search">
            <Search size={16} aria-hidden="true" /><span className="sr-only">{t("Найти рынок", "Find a market")}</span>
            <input type="search" placeholder={t("Найти рынок…", "Find a market…")} value={query} onChange={(event) => setFilters({ ...filters, query: event.target.value })} />
          </label>
          <label className="discovery-sort-select">
            <ArrowDownUp size={15} aria-hidden="true" /><span className="sr-only">{t("Порядок показа", "Sort by")}</span>
            <select value={sort} onChange={(event) => setFilters({ ...filters, sort: event.target.value as DiscoveryFilters["sort"] })}>
              {sortOptions.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
            </select>
            <ChevronDown size={14} aria-hidden="true" />
          </label>
        </div>
      </div>

      {showSubrow && (
        <div className="discovery-subrow">
          {category === "natural" && (
            <div className="discovery-subnav" role="group" aria-label={t("Подразделы природы", "Nature subcategories")}>
              {families.map((item) => (
                <button type="button" key={item.value} className={family === item.value ? "active" : undefined} aria-pressed={family === item.value} onClick={() => changeSection("natural", family === item.value ? "all" : item.value)}>
                  <item.icon size={14} aria-hidden="true" /><span>{item.label}</span>
                  <small>{countCards(markets.filter((market) => market.category === "natural" && market.kind === item.value))}</small>
                </button>
              ))}
            </div>
          )}
          {locations.length > 0 && (
            <label className="discovery-location">
              <span className="sr-only">{locationLabel}</span>
              <select value={location} onChange={(event) => setFilters({ ...filters, location: event.target.value })}>
                <option value="all">{category === "sports" ? t("Все лиги", "All leagues") : family === "natural_weather" ? t("Все города", "All cities") : category === "natural" && family === "all" ? t("Все места", "All locations") : t("Все страны", "All countries")}</option>
                {locations.map((item) => <option key={item.value} value={item.value}>{item.label}</option>)}
              </select>
            </label>
          )}
          {query && <button type="button" className="discovery-active-filter" onClick={() => setFilters({ ...filters, query: "" })}>«{query}»<X size={13} aria-hidden="true" /><span className="sr-only">{t("Убрать поиск", "Clear search")}</span></button>}
          {location !== "all" && <button type="button" className="discovery-active-filter" onClick={() => setFilters({ ...filters, location: "all" })}>{locations.find((item) => item.value === location)?.label}<X size={13} aria-hidden="true" /><span className="sr-only">{t("Убрать место", "Clear location")}</span></button>}
          {hasFilters && <button type="button" className="discovery-reset" onClick={reset}><X size={14} aria-hidden="true" />{t("Сбросить фильтры", "Reset filters")}</button>}
        </div>
      )}

      <div className="discovery-results">
        {cards.length > 0 ? (
          <div className="market-grid">
            {visibleCards.map((card) => card.kind === "event"
              ? <EventCard key={card.key} event={card.event} markets={card.markets} />
              : <MarketCard key={card.key} market={card.market} reference={references[card.market.id]} />)}
          </div>
        ) : (
          <div className="empty-state">
            <Search size={28} aria-hidden="true" />
            <strong>{t("Рынки не найдены", "No markets found")}</strong>
            <p>{t("Попробуйте изменить запрос или выбрать другой раздел.", "Try a different search or category.")}</p>
            <button type="button" onClick={reset}>{t("Сбросить фильтры", "Reset filters")}</button>
          </div>
        )}
        {visibleCount < cards.length && <button type="button" className="button button-ghost discovery-more" onClick={() => setVisibleCount((count) => count + cardPageSize)}>
          {t("Показать ещё", "Show more")}
        </button>}
        {children}
      </div>
    </section>
  );
}
