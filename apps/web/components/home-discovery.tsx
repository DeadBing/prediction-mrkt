"use client";

import { Search } from "lucide-react";
import { useMemo, useState, type ReactNode } from "react";
import { buildDiscoveryCards } from "@/lib/discovery-grouping";
import { discoveryMarketMatchesQuery } from "@/lib/grouped-market-copy";
import { homeDiscoveryCopy } from "@/lib/home-discovery-copy";
import type { Category, DiscoveryEvent, MarketSummary } from "@/lib/types";
import { useI18n } from "./i18n-provider";
import { EventCard } from "./event-card";
import { MarketCard } from "./market-card";

export function HomeDiscovery({
  categories,
  markets,
  events,
  children,
}: {
  categories: Category[];
  markets: MarketSummary[];
  events: DiscoveryEvent[];
  children?: ReactNode;
}) {
  const { locale, t } = useI18n();
  const heading = homeDiscoveryCopy(locale);
  const [category, setCategory] = useState("all");
  const [query, setQuery] = useState("");

  const visibleMarkets = useMemo(() => {
    return markets.filter((market) => {
      const categoryMatches = category === "all" || market.category === category;
      return categoryMatches && discoveryMarketMatchesQuery(market, query, locale);
    });
  }, [category, locale, markets, query]);

  // Filter first, then fold. A query that hits one variant of a grouped event collapses to that market card.
  const cards = useMemo(() => buildDiscoveryCards(visibleMarkets, events), [events, visibleMarkets]);

  return (
    <section className="discovery-section" aria-labelledby="discovery-title">
      <div className="section-heading discovery-heading">
        <div>
          <span className="section-kicker">{heading.kicker}</span>
          <h2 id="discovery-title">{heading.title}</h2>
        </div>
        <label className="market-search">
          <Search size={18} aria-hidden="true" />
          <span className="sr-only">{t("Найти рынок", "Find a market")}</span>
          <input
            type="search"
            placeholder={t("Найти рынок", "Find a market")}
            value={query}
            onChange={(event) => setQuery(event.target.value)}
          />
        </label>
      </div>

      <div className="category-bar" role="group" aria-label={t("Фильтр по категориям", "Category filter")}>
        <div className="category-scroll">
          {categories.map((item) => (
            <button
              key={item.id}
              type="button"
              className={category === item.slug ? "active" : undefined}
              aria-pressed={category === item.slug}
              onClick={() => setCategory(item.slug)}
            >
              {item.label}<span>{item.count}</span>
            </button>
          ))}
        </div>
      </div>

      <div className="home-body">
        {cards.length > 0 ? (
          <div className="market-grid">
            {cards.map((card, index) => {
              const featured = index === 0 && category === "all" && !query;
              return card.kind === "event"
                ? <EventCard key={card.key} event={card.event} markets={card.markets} featured={featured} />
                : <MarketCard key={card.key} market={card.market} featured={featured} />;
            })}
          </div>
        ) : (
          <div className="empty-state">
            <strong>{t("Рынки не найдены", "No markets found")}</strong>
            <p>{t("Попробуйте изменить запрос или выбрать другую категорию.", "Try a different search or category.")}</p>
            <button type="button" onClick={() => { setQuery(""); setCategory("all"); }}>{t("Сбросить фильтры", "Reset filters")}</button>
          </div>
        )}
        {children}
      </div>
    </section>
  );
}
