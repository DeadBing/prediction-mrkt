"use client";

import { Activity, ArrowDownUp, Bitcoin, ChartNoAxesCombined, ChevronDown, CloudSun, Globe2, LayoutGrid, Leaf, Search, SlidersHorizontal, Trophy, X } from "lucide-react";
import { useMemo, useState, type ReactNode } from "react";
import { buildDiscoveryCards } from "@/lib/discovery-grouping";
import { localizedCategoryLabel } from "@/lib/category-copy";
import { changeDiscoverySection, discoveryLocation, discoverySubcategories, selectCatalogMarkets, selectFilteredDiscoveryCards, type DiscoveryFilters } from "@/lib/home-discovery";
import { homeDiscoveryCopy } from "@/lib/home-discovery-copy";
import type { Category, DiscoveryEvent, MarketSummary } from "@/lib/types";
import { useI18n } from "./i18n-provider";
import { EventCard } from "./event-card";
import { MarketCard } from "./market-card";

const initialFilters: DiscoveryFilters = { category: "all", subcategory: "all", location: "all", query: "", sort: "recommended" };
const categoryIcons = { all: LayoutGrid, crypto: Bitcoin, forex: ArrowDownUp, economy: ChartNoAxesCombined, natural: Leaf, sports: Trophy };

export function HomeDiscovery({ categories, markets, events, children }: {
  categories: Category[];
  markets: MarketSummary[];
  events: DiscoveryEvent[];
  children?: ReactNode;
}) {
  const { locale, localeTag, t } = useI18n();
  const heading = homeDiscoveryCopy(locale);
  const [filters, setFilters] = useState(initialFilters);
  const [filtersOpen, setFiltersOpen] = useState(false);
  const { category, subcategory, location, query, sort } = filters;
  const changeSection = (nextCategory: string, nextSubcategory = "all") =>
    setFilters((current) => changeDiscoverySection(current, nextCategory, nextSubcategory));
  const reset = () => setFilters(initialFilters);
  const cards = useMemo(() => selectFilteredDiscoveryCards(markets, events, filters, locale, categories), [categories, events, filters, locale, markets]);
  const countCards = (items: MarketSummary[]) => buildDiscoveryCards(items, events).length.toLocaleString(localeTag);
  const sections = categories.some((item) => item.slug === "all") ? categories : [{ id: "all", slug: "all", label: t("Все рынки", "All markets"), count: 0 }, ...categories];
  const selectedSubcategory = discoverySubcategories(categories.find((item) => item.slug === category), locale)
    .find((item) => item.id === subcategory);
  const family = selectedSubcategory?.legacyKind ?? "all";
  const locations = useMemo(() => {
    if (category === "all") return [];
    const values = selectCatalogMarkets(markets, events, categories, category, subcategory)
      .map((market) => discoveryLocation(market, locale))
      .filter((value) => value !== null);
    return [...new Map(values.map((value) => [value.value, value])).values()].sort((a, b) => a.label.localeCompare(b.label, locale));
  }, [categories, category, events, locale, markets, subcategory]);
  const categoryLabel = category === "all" ? t("Все рынки", "All markets") : localizedCategoryLabel(category, locale, categories.find((item) => item.slug === category)?.label);
  const subcategoryLabel = selectedSubcategory?.label;
  const title = subcategoryLabel ?? (category === "all" ? heading.title : categoryLabel);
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

  return (
    <section className="discovery-section" aria-labelledby="discovery-title">
      <button type="button" className="discovery-mobile-toggle" aria-expanded={filtersOpen} aria-controls="discovery-filters" onClick={() => setFiltersOpen(!filtersOpen)}>
        <SlidersHorizontal size={17} /> {t("Разделы и фильтры", "Categories & filters")}
        <span>{subcategoryLabel ?? categoryLabel}</span><ChevronDown size={16} />
      </button>

      <aside id="discovery-filters" className={`discovery-filters ${filtersOpen ? "is-open" : ""}`} aria-label={t("Разделы и фильтры", "Categories and filters")}>
        <div className="discovery-filter-heading"><SlidersHorizontal size={15} /><span>{t("Обзор рынков", "Explore markets")}</span></div>
        <label className="market-search">
          <Search size={16} aria-hidden="true" /><span className="sr-only">{t("Найти рынок", "Find a market")}</span>
          <input type="search" placeholder={t("Найти рынок…", "Find a market…")} value={query} onChange={(event) => setFilters({ ...filters, query: event.target.value })} />
        </label>

        <nav className="discovery-nav" aria-label={t("Разделы рынков", "Market categories")}>
          <span className="discovery-filter-label">{t("Разделы", "Categories")}</span>
          {sections.map((item) => {
            const Icon = categoryIcons[item.slug as keyof typeof categoryIcons] ?? Globe2;
            const selected = category === item.slug;
            const children = discoverySubcategories(item, locale);
            return (
              <div key={item.id}>
                <button type="button" className={`discovery-nav-item ${selected ? "active" : ""}`} aria-pressed={selected} onClick={() => changeSection(item.slug)}>
                  <Icon size={18} aria-hidden="true" />
                  <span>{item.slug === "all" ? t("Все рынки", "All markets") : localizedCategoryLabel(item.slug, locale, item.label)}</span>
                  <small>{countCards(markets.filter((market) => item.slug === "all" || market.category === item.slug))}</small>
                </button>
                {selected && children.length > 0 && (
                  <div className="discovery-subnav" role="group" aria-label={t("Подкатегории", "Subcategories")}>
                    {children.map((child) => {
                      const ChildIcon = child.legacyKind === "natural_weather" ? CloudSun : child.legacyKind === "natural_earthquake" ? Activity : Globe2;
                      return <button type="button" key={child.id} className={subcategory === child.id ? "active" : undefined} aria-pressed={subcategory === child.id} onClick={() => changeSection(item.slug, child.id)}>
                        <ChildIcon size={15} aria-hidden="true" /><span>{child.label}</span>
                        <small>{countCards(selectCatalogMarkets(markets, events, categories, item.slug, child.id))}</small>
                      </button>;
                    })}
                  </div>
                )}
              </div>
            );
          })}
        </nav>

        {locations.length > 0 && (
          <label className="discovery-location">
            <span className="discovery-filter-label">{family === "natural_weather" ? t("Город", "City") : category === "natural" && family === "all" ? t("Место", "Location") : t("Страна", "Country")}</span>
            <select value={location} onChange={(event) => setFilters({ ...filters, location: event.target.value })}>
              <option value="all">{family === "natural_weather" ? t("Все города", "All cities") : category === "natural" && family === "all" ? t("Все места", "All locations") : t("Все страны", "All countries")}</option>
              {locations.map((item) => <option key={item.value} value={item.value}>{item.label}</option>)}
            </select>
          </label>
        )}

        <fieldset className="discovery-sort">
          <legend className="discovery-filter-label">{t("Порядок показа", "Sort by")}</legend>
          {([
            ["recommended", t("Рекомендуемые", "Recommended")],
            ["volume", t("По объёму торгов", "Trading volume")],
            ["closing", t("Скоро закроются", "Closing soon")],
          ] as const).map(([value, label]) => (
            <label key={value}><input type="radio" name="discovery-sort" value={value} checked={sort === value} onChange={() => setFilters({ ...filters, sort: value })} /><span>{label}</span></label>
          ))}
        </fieldset>
        {hasFilters && <button type="button" className="discovery-reset" onClick={reset}><X size={14} />{t("Сбросить фильтры", "Reset filters")}</button>}
      </aside>

      <div className="discovery-results">
        <div className="discovery-heading">
          <div className="discovery-breadcrumb"><span>{heading.kicker}</span>{category !== "all" && <><span>/</span><span>{categoryLabel}</span></>}{subcategoryLabel && <><span>/</span><span>{subcategoryLabel}</span></>}</div>
          <div className="discovery-title-row"><h2 id="discovery-title">{title}</h2><span className="discovery-result-count" role="status">{t("Найдено", "Found")}: {cards.length.toLocaleString(localeTag)}</span></div>
          <p>{descriptions[family !== "all" ? family : category] ?? descriptions.all}</p>
          {(query || location !== "all") && <div className="discovery-active-filters">
            {query && <button type="button" onClick={() => setFilters({ ...filters, query: "" })}>{query}<X size={13} /><span className="sr-only">{t("Убрать поиск", "Clear search")}</span></button>}
            {location !== "all" && <button type="button" onClick={() => setFilters({ ...filters, location: "all" })}>{locations.find((item) => item.value === location)?.label}<X size={13} /><span className="sr-only">{t("Убрать место", "Clear location")}</span></button>}
          </div>}
        </div>
        {cards.length > 0 ? (
          <div className="market-grid">
            {cards.map((card) => card.kind === "event"
              ? <EventCard key={card.key} event={card.event} markets={card.markets} />
              : <MarketCard key={card.key} market={card.market} />)}
          </div>
        ) : (
          <div className="empty-state">
            <Search size={28} aria-hidden="true" />
            <strong>{t("Рынки не найдены", "No markets found")}</strong>
            <p>{t("Попробуйте изменить запрос или выбрать другой раздел.", "Try a different search or category.")}</p>
            <button type="button" onClick={reset}>{t("Сбросить фильтры", "Reset filters")}</button>
          </div>
        )}
        {children}
      </div>
    </section>
  );
}
