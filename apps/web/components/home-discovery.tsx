"use client";

import { Search, SlidersHorizontal } from "lucide-react";
import { useMemo, useState } from "react";
import type { Category, MarketSummary } from "@/lib/types";
import { MarketCard } from "./market-card";

export function HomeDiscovery({ categories, markets }: { categories: Category[]; markets: MarketSummary[] }) {
  const [category, setCategory] = useState("all");
  const [query, setQuery] = useState("");

  const visibleMarkets = useMemo(() => {
    const normalizedQuery = query.trim().toLocaleLowerCase("ru");
    return markets.filter((market) => {
      const categoryMatches = category === "all" || market.category === category;
      const queryMatches = !normalizedQuery || `${market.title} ${market.eyebrow}`.toLocaleLowerCase("ru").includes(normalizedQuery);
      return categoryMatches && queryMatches;
    });
  }, [category, markets, query]);

  return (
    <section className="discovery-section" aria-labelledby="discovery-title">
      <div className="section-heading discovery-heading">
        <div>
          <span className="section-kicker">Открытые рынки</span>
          <h2 id="discovery-title">Что прогнозирует сообщество</h2>
        </div>
        <label className="market-search">
          <Search size={18} aria-hidden="true" />
          <span className="sr-only">Найти рынок</span>
          <input
            type="search"
            placeholder="Найти рынок"
            value={query}
            onChange={(event) => setQuery(event.target.value)}
          />
        </label>
      </div>

      <div className="category-bar" role="group" aria-label="Фильтр по категориям">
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
        <button className="filter-button" type="button" aria-label="Дополнительные фильтры">
          <SlidersHorizontal size={17} />
          Фильтры
        </button>
      </div>

      {visibleMarkets.length > 0 ? (
        <div className="market-grid">
          {visibleMarkets.map((market, index) => (
            <MarketCard key={market.id} market={market} featured={index === 0 && category === "all" && !query} />
          ))}
        </div>
      ) : (
        <div className="empty-state">
          <strong>Рынки не найдены</strong>
          <p>Попробуйте изменить запрос или выбрать другую категорию.</p>
          <button type="button" onClick={() => { setQuery(""); setCategory("all"); }}>Сбросить фильтры</button>
        </div>
      )}
    </section>
  );
}
