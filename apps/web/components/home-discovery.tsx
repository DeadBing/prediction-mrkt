"use client";

import { Search } from "lucide-react";
import { useMemo, useState } from "react";
import type { Category, MarketSummary } from "@/lib/types";
import { useI18n } from "./i18n-provider";
import { MarketCard } from "./market-card";

export function HomeDiscovery({ categories, markets }: { categories: Category[]; markets: MarketSummary[] }) {
  const { localeTag, t } = useI18n();
  const [category, setCategory] = useState("all");
  const [query, setQuery] = useState("");

  const visibleMarkets = useMemo(() => {
    const normalizedQuery = query.trim().toLocaleLowerCase(localeTag);
    return markets.filter((market) => {
      const categoryMatches = category === "all" || market.category === category;
      const queryMatches = !normalizedQuery || `${market.title} ${market.eyebrow}`.toLocaleLowerCase(localeTag).includes(normalizedQuery);
      return categoryMatches && queryMatches;
    });
  }, [category, localeTag, markets, query]);

  return (
    <section className="discovery-section" aria-labelledby="discovery-title">
      <div className="section-heading discovery-heading">
        <div>
          <span className="section-kicker">{t("Часовые контракты", "Hourly contracts")}</span>
          <h2 id="discovery-title">{t("Ближайшие рынки BTC и ETH", "Upcoming BTC and ETH markets")}</h2>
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

      {visibleMarkets.length > 0 ? (
        <div className="market-grid">
          {visibleMarkets.map((market, index) => (
            <MarketCard key={market.id} market={market} featured={index === 0 && category === "all" && !query} />
          ))}
        </div>
      ) : (
        <div className="empty-state">
          <strong>{t("Рынки не найдены", "No markets found")}</strong>
          <p>{t("Попробуйте изменить запрос или выбрать другую категорию.", "Try a different search or category.")}</p>
          <button type="button" onClick={() => { setQuery(""); setCategory("all"); }}>{t("Сбросить фильтры", "Reset filters")}</button>
        </div>
      )}
    </section>
  );
}
