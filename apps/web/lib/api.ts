import "server-only";

import { cookies } from "next/headers";
import { activeSeason, homeSnapshot, leaderboardEntries, marketDetails, portfolio, profiles } from "./mock-data";
import { localeTag, pick, type Locale } from "./locale";
import { getServerLocale } from "./server-locale";
import type {
  Category,
  AccountOrder,
  AccountOrderStatus,
  AccountTrade,
  BalanceMovement,
  HomeSnapshot,
  LeaderboardEntry,
  LeaderboardPeriod,
  MarketDetail,
  MarketKind,
  MarketStatus,
  MarketSummary,
  OpenOrder,
  OrderBookLevel,
  Outcome,
  PortfolioSnapshot,
  PredictionMarketApi,
  Season,
} from "./types";

const ATOMS_PER_VUSD = 10_000;
const OUTCOME_COLORS = ["#c9ff65", "#6ee7ff", "#ffb86b", "#a78bfa", "#ff7474", "#67e8b4", "#f9a8d4", "#93c5fd", "#fde047", "#d8b4fe"];

interface BackendCategory {
  id: string;
  slug: string;
  title: string;
}

interface BackendEvent {
  id: string;
  categoryId: string;
  slug: string;
  title: string;
  description: string | null;
  imageUrl: string | null;
  startsAt: string | null;
}

interface BackendOutcome {
  outcomeId: string;
  slug?: string;
  title: string;
  initialProbabilityBps: number;
  bestBidAtoms: number | null;
  bestAskAtoms: number | null;
  lastPriceAtoms: number | null;
}

interface BackendMarket {
  id: string;
  eventId: string;
  slug: string;
  title: string;
  rules: string;
  template: string;
  status: string;
  opensAt: string;
  closesAt: string;
  expectedResolutionAt: string | null;
  sourceProvider: string | null;
  sourceSymbol: string | null;
  sourceInterval: string | null;
  bookVersion: number;
  volumeAtoms: number;
  traderCount: number;
  liquidityAtoms: number;
  outcomes: BackendOutcome[];
  recentTrades: BackendRecentTrade[];
  resolution: {
    id: string;
    revisionNumber: number;
    correctionKind: string | null;
    method: string;
    status: string;
    winningOutcomeId: string | null;
    payouts: Array<{ outcomeId: string; payoutAtoms: number }>;
    evidenceJson: string;
    sourceUrl: string | null;
    proposedAt: string;
    confirmedAt: string | null;
    disputeStatus: string | null;
    compensationAtoms: number;
    compensatedAt: string | null;
  } | null;
}

interface BackendRecentTrade {
  id: string;
  outcomeId: string;
  priceAtoms: number;
  quantity?: number;
  qty?: number;
  createdAt: string;
}

interface BackendHomeMarket {
  id: string;
  eventId: string;
  slug: string;
  title: string;
  template: string;
  closesAt: string;
  bookVersion: number;
}

interface BackendHome {
  categories: BackendCategory[];
  featuredMarkets: BackendHomeMarket[];
}

interface BackendBookLevel {
  priceAtoms: number;
  quantity: number;
}

interface BackendBook {
  marketId: string;
  outcomes: Array<{
    id: string;
    title: string;
    bids: BackendBookLevel[];
    asks: BackendBookLevel[];
  }>;
}

interface BackendAuthenticatedUser {
  id: string;
  email: string;
  displayName: string;
  handle: string;
  avatarUrl?: string | null;
  bio?: string;
  isPublic?: boolean;
  role: string;
  walletId: string;
  availableAtoms: number;
  reservedAtoms: number;
}

interface BackendLeaderboard {
  season: {
    id: string;
    title: string;
    startsAt: string;
    endsAt: string | null;
  };
  entries: Array<{
    rank: number;
    handle: string;
    displayName: string;
    avatarUrl: string | null;
    scoreAtoms: number;
    realizedPnlAtoms: number;
    accuracyBps: number;
    settledMarkets: number;
    streak: number;
  }>;
}

interface BackendPublicProfile {
  handle: string;
  displayName: string;
  avatarUrl: string | null;
  bio: string;
  joinedAt: string;
  stats: {
    scoreAtoms: number;
    realizedPnlAtoms: number;
    accuracyBps: number;
    settledMarkets: number;
    rank: number;
  };
  recentMarkets: Array<{
    id?: string;
    marketId?: string;
    marketSlug?: string;
    title?: string;
    marketTitle?: string;
    outcome?: string;
    outcomeTitle?: string;
    result?: string;
    won?: boolean;
    pnlAtoms?: number;
    realizedPnlAtoms?: number;
    resolvedAt?: string;
    settledAt?: string;
  }>;
}

interface BackendWallet {
  id: string;
  availableAtoms: number;
  reservedAtoms: number;
  availableCredits: number;
  reservedCredits: number;
}

interface BackendPosition {
  marketId: string;
  marketSlug: string;
  marketTitle: string;
  status: string;
  closesAt: string;
  outcomeId: string;
  outcomeTitle: string;
  outcomeSortOrder: number;
  quantity: number;
  reservedQuantity: number;
  freeQuantity: number;
  costBasisAtoms: number;
  averageEntryAtoms: number;
  markPriceAtoms: number;
  markValueAtoms: number;
  realizedPnlAtoms: number;
}

interface BackendOrder {
  id: string;
  marketId: string;
  marketSlug: string;
  marketTitle: string;
  outcomeId: string;
  outcomeTitle: string;
  outcomeSortOrder: number;
  side: string;
  timeInForce: string;
  source: string;
  limitPriceAtoms: number;
  quantity: number;
  filledQuantity: number;
  remainingQuantity: number;
  status: string;
  createdAt: string;
  closedAt: string | null;
}

interface BackendFill {
  id: string;
  marketId: string;
  marketSlug: string;
  marketTitle: string;
  outcomeId: string;
  outcomeTitle: string;
  side: string;
  priceAtoms: number;
  quantity: number;
  grossAtoms: number;
  createdAt: string;
  isMaker: boolean;
}

interface BackendLedgerEntry {
  id: string;
  journalId: string;
  type: string;
  reference: string;
  bucket: string;
  amountAtoms: number;
  createdAt: string;
}

interface MarketMappingContext {
  events: Map<string, BackendEvent>;
  categories: Map<string, BackendCategory>;
  featuredIds?: Set<string>;
}

export class BackendApiError extends Error {
  constructor(
    message: string,
    public readonly status: number,
  ) {
    super(message);
    this.name = "BackendApiError";
  }
}

function atomsToVusd(value: number): number {
  return value / ATOMS_PER_VUSD;
}

function probabilityFromOutcome(outcome: BackendOutcome): number {
  const marketPrice = outcome.lastPriceAtoms
    ?? (outcome.bestBidAtoms !== null && outcome.bestAskAtoms !== null
      ? (outcome.bestBidAtoms + outcome.bestAskAtoms) / 2
      : outcome.bestBidAtoms ?? outcome.bestAskAtoms ?? outcome.initialProbabilityBps);
  return Math.max(0, Math.min(100, Math.round(marketPrice / 100)));
}

function mapMarketStatus(status: string): MarketStatus {
  switch (status.trim().toLocaleLowerCase("en")) {
    case "draft": return "draft";
    case "scheduled": return "scheduled";
    case "open": return "open";
    case "suspended": return "suspended";
    case "closing": return "closing";
    case "closed": return "closed";
    case "resolving": return "resolving";
    case "settling": return "settling";
    case "settled": return "settled";
    case "cancelled": return "cancelled";
    default: throw new Error(`Unsupported market status: ${status}`);
  }
}

function mapMarketKind(template: string | undefined): MarketKind {
  return template === "PriceDirection" ? "price_direction" : "manual";
}

function localizeKnownOutcomeTitle(title: string, locale: Locale): string {
  if (/NOT[_\s-]?UP/i.test(title)) return pick(locale, "Нет / NOT_UP", "No / NOT_UP");
  if (/(?:^|[^A-Z_])UP(?:$|[^A-Z_])/i.test(title)) return pick(locale, "Да / UP", "Yes / UP");
  return title;
}

function mapOutcome(outcome: BackendOutcome, index: number, locale: Locale, automatic: boolean): Outcome {
  const title = automatic ? localizeKnownOutcomeTitle(outcome.title, locale) : outcome.title;
  return {
    id: outcome.outcomeId,
    label: title,
    shortLabel: title,
    probability: probabilityFromOutcome(outcome),
    change24h: null,
    color: OUTCOME_COLORS[index % OUTCOME_COLORS.length],
  };
}

function displaySymbol(market: Pick<BackendMarket, "sourceSymbol" | "slug">): string | null {
  if (market.sourceSymbol) return market.sourceSymbol.replace("-", "/");
  const match = /^(btc|eth)-usdt/i.exec(market.slug);
  return match ? `${match[1].toUpperCase()}/USDT` : null;
}

function localizedCategoryTitle(category: BackendCategory | undefined, locale: Locale): string | undefined {
  if (!category) return undefined;
  if (category.slug === "crypto") return pick(locale, "Криптовалюты", "Cryptocurrency");
  return category.title;
}

function localizedAutomaticTitle(market: Pick<BackendMarket, "template" | "sourceSymbol" | "slug" | "title">, locale: Locale): string {
  if (market.template !== "PriceDirection") return market.title;
  const symbol = displaySymbol(market);
  if (!symbol) return market.title;
  return pick(locale,
    `Будет ли цена закрытия ${symbol} выше цены открытия за час наблюдения?`,
    `Will the ${symbol} closing price be higher than its opening price over the observation hour?`);
}

function localizeKnownMarketTitle(title: string, locale: Locale): string {
  const symbol = /(BTC|ETH)\/USDT/i.exec(title)?.[0]?.toUpperCase();
  if (symbol && /Будет ли цена закрытия|будет ли цена закрытия часа|closing price be higher than (?:its|the) opening price/i.test(title)) {
    return pick(locale,
      `Будет ли цена закрытия ${symbol} выше цены открытия за час наблюдения?`,
      `Will the ${symbol} closing price be higher than its opening price over the observation hour?`);
  }
  return title;
}

function automaticRules(market: BackendMarket, locale: Locale): string[] | null {
  if (market.template !== "PriceDirection") return null;
  const symbol = displaySymbol(market) ?? market.sourceSymbol ?? "the selected symbol";
  return locale === "en" ? [
    `The outcome source is the final Binance Spot one-hour candle for ${symbol} over the exact published interval.`,
    "UP wins when close > open; NOT_UP wins when close <= open.",
    "The result is published only after two matching Binance confirmations. Unavailable or conflicting data remains pending for retry and is not automatically voided.",
  ] : [
    `Источник результата — окончательная часовая свеча Binance Spot ${symbol} за точный указанный период.`,
    "UP выигрывает, если close > open; NOT_UP выигрывает, если close <= open.",
    "Результат публикуется только после двух совпавших подтверждений Binance; недоступные или расходящиеся данные остаются на повторной проверке без автоматического void.",
  ];
}

function mapMarketSummary(market: BackendMarket, context: MarketMappingContext, locale: Locale): MarketSummary {
  const predictionEvent = context.events.get(market.eventId);
  const category = predictionEvent ? context.categories.get(predictionEvent.categoryId) : undefined;
  const template = market.template;
  const outcomes = market.outcomes.map((outcome, index) => mapOutcome(outcome, index, locale, template === "PriceDirection"));
  return {
    id: market.id,
    slug: market.slug,
    eyebrow: [localizedCategoryTitle(category, locale), template === "PriceDirection" ? pick(locale, "авто-маркет", "automated market") : predictionEvent?.title].filter(Boolean).join(" · "),
    title: localizedAutomaticTitle(market, locale),
    category: category?.slug ?? "other",
    kind: mapMarketKind(template),
    status: mapMarketStatus(market.status),
    opensAt: market.opensAt,
    closesAt: market.closesAt,
    outcomes,
    volume: atomsToVusd(market.volumeAtoms),
    traders: market.traderCount,
    liquidity: atomsToVusd(market.liquidityAtoms),
    featured: context.featuredIds?.has(market.id) ?? false,
    sparkline: [],
  };
}

function mapBookLevels(levels: BackendBookLevel[]): OrderBookLevel[] {
  let cumulative = 0;
  return levels.map((level) => {
    cumulative += level.quantity;
    return {
      price: atomsToVusd(level.priceAtoms),
      quantity: level.quantity,
      total: cumulative,
    };
  });
}

function initialsFor(displayName: string, locale: Locale): string {
  return displayName
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map((part) => part[0]?.toLocaleUpperCase(localeTag(locale)) ?? "")
    .join("") || "?";
}

function mapLeaderboard(payload: BackendLeaderboard, locale: Locale): { season: Season; entries: LeaderboardEntry[] } {
  const now = Date.now();
  return {
    season: {
      id: payload.season.id,
      label: payload.season.title,
      startsAt: payload.season.startsAt,
      endsAt: payload.season.endsAt,
      status: payload.season.endsAt && new Date(payload.season.endsAt).getTime() < now ? "finished" : "active",
      prizeLabel: pick(locale, "Рейтинг по рассчитанным рынкам", "Ranking based on settled markets"),
    },
    entries: payload.entries.map((entry) => ({
      rank: entry.rank,
      handle: entry.handle,
      displayName: entry.displayName,
      initials: initialsFor(entry.displayName, locale),
      avatarUrl: entry.avatarUrl,
      score: atomsToVusd(entry.scoreAtoms),
      volume: atomsToVusd(entry.realizedPnlAtoms),
      settledMarkets: entry.settledMarkets,
      accuracy: entry.accuracyBps / 100,
      streak: entry.streak,
    })),
  };
}

export class HttpPredictionMarketAdapter implements PredictionMarketApi {
  private readonly baseUrl: string;

  constructor(baseUrl: string) {
    this.baseUrl = baseUrl.replace(/\/+$/, "");
  }

  private async request<T>(path: string, includeRequestCookies = false): Promise<T> {
    const headers = new Headers({ Accept: "application/json" });
    if (includeRequestCookies) {
      const cookieHeader = (await cookies()).toString();
      if (cookieHeader) headers.set("Cookie", cookieHeader);
    }

    const response = await fetch(`${this.baseUrl}${path}`, {
      headers,
      cache: "no-store",
      signal: AbortSignal.timeout(10_000),
    });
    if (!response.ok) {
      throw new BackendApiError(`Backend request ${path} failed with ${response.status}.`, response.status);
    }
    return response.json() as Promise<T>;
  }

  private async getCatalogContext() {
    const [home, categories, events, markets] = await Promise.all([
      this.request<BackendHome>("/home"),
      this.request<BackendCategory[]>("/catalog/categories"),
      this.request<BackendEvent[]>("/catalog/events"),
      this.request<BackendMarket[]>("/markets"),
    ]);
    return {
      home,
      categories,
      events,
      markets,
      context: {
        events: new Map(events.map((event) => [event.id, event])),
        categories: new Map(categories.map((category) => [category.id, category])),
        featuredIds: new Set(home.featuredMarkets.map((market) => market.id)),
      } satisfies MarketMappingContext,
    };
  }

  async getHome(): Promise<HomeSnapshot> {
    const locale = await getServerLocale();
    const [{ home, categories, events, markets, context }, leaderboard] = await Promise.all([
      this.getCatalogContext(),
      this.getLeaderboard("week"),
    ]);
    const featuredOrder = new Map(home.featuredMarkets.map((market, index) => [market.id, index]));
    const featured = markets
      .filter((market) => featuredOrder.has(market.id) && mapMarketStatus(market.status) === "open")
      .sort((left, right) => (featuredOrder.get(left.id) ?? 0) - (featuredOrder.get(right.id) ?? 0));
    const featuredIds = new Set(featured.map((market) => market.id));
    const scheduled = markets
      .filter((market) => mapMarketStatus(market.status) === "scheduled" && !featuredIds.has(market.id))
      .sort((left, right) => Date.parse(left.opensAt) - Date.parse(right.opensAt));
    const fallbackOpen = markets
      .filter((market) => mapMarketStatus(market.status) === "open" && !featuredIds.has(market.id))
      .sort((left, right) => Date.parse(left.closesAt) - Date.parse(right.closesAt));
    const visibleMarkets = [...featured, ...fallbackOpen, ...scheduled].slice(0, 12);
    const mappedMarkets = visibleMarkets.map((market) => mapMarketSummary(market, context, locale));
    const eventById = new Map(events.map((event) => [event.id, event]));
    const countByCategory = new Map<string, number>();
    for (const market of visibleMarkets) {
      const categoryId = eventById.get(market.eventId)?.categoryId;
      if (categoryId) countByCategory.set(categoryId, (countByCategory.get(categoryId) ?? 0) + 1);
    }
    const homeCategoryOrder = new Map(home.categories.map((category, index) => [category.id, index]));
    const mappedCategories: Category[] = categories
      .slice()
      .sort((left, right) => (homeCategoryOrder.get(left.id) ?? 999) - (homeCategoryOrder.get(right.id) ?? 999))
      .map((category) => ({ id: category.id, slug: category.slug, label: localizedCategoryTitle(category, locale) ?? category.title, count: countByCategory.get(category.id) ?? 0 }));

    return {
      categories: [{ id: "all", slug: "all", label: pick(locale, "Все рынки", "All markets"), count: mappedMarkets.length }, ...mappedCategories],
      markets: mappedMarkets,
      platformStats: {
        volume24h: null,
        openMarkets: mappedMarkets.filter((market) => market.status === "open").length,
        tradersOnline: null,
      },
      pulse: mappedMarkets.slice(0, 4).map((market) => ({
        id: market.id,
        label: market.outcomes[0] ? `${market.outcomes[0].shortLabel} · ${market.title}` : market.title,
        value: market.outcomes[0]?.probability ?? 50,
        change: market.outcomes[0]?.change24h ?? null,
        slug: market.slug,
      })),
      leaderboard: leaderboard.entries.slice(0, 5),
    };
  }

  async getMarket(slug: string): Promise<MarketDetail | null> {
    let rawMarket: BackendMarket;
    try {
      rawMarket = await this.request<BackendMarket>(`/markets/by-slug/${encodeURIComponent(slug)}`);
    } catch (error) {
      if (error instanceof BackendApiError && error.status === 404) return null;
      throw error;
    }
    return this.getMarketDetail(rawMarket);
  }

  async getMarketById(id: string): Promise<MarketDetail | null> {
    let rawMarket: BackendMarket;
    try {
      rawMarket = await this.request<BackendMarket>(`/markets/${encodeURIComponent(id)}`);
    } catch (error) {
      if (error instanceof BackendApiError && error.status === 404) return null;
      throw error;
    }
    return this.getMarketDetail(rawMarket);
  }

  private async getMarketDetail(rawMarket: BackendMarket): Promise<MarketDetail> {
    const locale = await getServerLocale();
    const [categories, events] = await Promise.all([
      this.request<BackendCategory[]>("/catalog/categories"),
      this.request<BackendEvent[]>("/catalog/events"),
    ]);
    const context: MarketMappingContext = {
      events: new Map(events.map((event) => [event.id, event])),
      categories: new Map(categories.map((category) => [category.id, category])),
    };
    const book = await this.request<BackendBook>(`/markets/${rawMarket.id}/book`);
    const summary = mapMarketSummary(rawMarket, context, locale);
    const predictionEvent = events.find((event) => event.id === rawMarket.eventId);
    const category = predictionEvent ? categories.find((item) => item.id === predictionEvent.categoryId) : undefined;
    const bookByOutcome = new Map(book.outcomes.map((outcome) => [outcome.id, outcome]));
    const rules = automaticRules(rawMarket, locale)
      ?? rawMarket.rules.split(/\r?\n(?:\s*\r?\n)*/).map((rule) => rule.trim()).filter(Boolean);
    const providerKey = rawMarket.sourceProvider?.toLocaleLowerCase("en");
    const provider = providerKey === "binance"
      ? "Binance Spot"
      : providerKey === "mock"
        ? pick(locale, "Детерминированный demo-источник", "Deterministic demo source")
        : rawMarket.sourceProvider;
    const sourceParts = [provider, rawMarket.sourceSymbol, rawMarket.sourceInterval].filter(Boolean);

    let resolutionEvidence: Record<string, unknown> = {};
    if (rawMarket.resolution?.evidenceJson) {
      try {
        const parsed = JSON.parse(rawMarket.resolution.evidenceJson) as unknown;
        if (parsed && typeof parsed === "object" && !Array.isArray(parsed)) resolutionEvidence = parsed as Record<string, unknown>;
      } catch {
        resolutionEvidence = { note: pick(locale, "Доказательство сохранено сервером, но не может быть показано как структурированные данные.", "The evidence was stored by the server but cannot be displayed as structured data.") };
      }
    }

    return {
      ...summary,
      eventTitle: summary.kind === "price_direction"
        ? pick(locale, "Почасовые рынки криптовалют", "Hourly cryptocurrency markets")
        : predictionEvent?.title ?? localizedCategoryTitle(category, locale) ?? pick(locale, "Рынок прогнозов", "Prediction market"),
      description: summary.kind === "price_direction"
        ? pick(locale, "Автоматические часовые рынки BTC/USDT и ETH/USDT по окончательным свечам Binance Spot.", "Automated hourly BTC/USDT and ETH/USDT markets settled using final Binance Spot candles.")
        : predictionEvent?.description ?? pick(locale, "Описание события не указано.", "No event description was provided."),
      rules,
      sourceLabel: sourceParts.length > 0 ? sourceParts.join(" · ") : pick(locale, "Источник определяется условиями рынка", "The source is defined by the market rules"),
      sourceUrlLabel: sourceParts.length > 0 ? pick(locale, "Параметры источника зафиксированы", "Source parameters are fixed") : pick(locale, "Источник описан в условиях", "The source is described in the rules"),
      reference: rawMarket.sourceProvider && rawMarket.sourceSymbol && rawMarket.sourceInterval ? {
        provider: rawMarket.sourceProvider,
        symbol: rawMarket.sourceSymbol,
        interval: rawMarket.sourceInterval,
      } : null,
      observationStartsAt: summary.kind === "price_direction" ? rawMarket.closesAt : null,
      observationEndsAt: summary.kind === "price_direction" ? rawMarket.expectedResolutionAt ?? null : null,
      challengeWindowMinutes: 5,
      resolvedAt: summary.kind === "price_direction" ? rawMarket.expectedResolutionAt ?? null : null,
      resolution: rawMarket.resolution ? {
        id: rawMarket.resolution.id,
        revisionNumber: rawMarket.resolution.revisionNumber,
        correctionKind: rawMarket.resolution.correctionKind,
        method: rawMarket.resolution.method,
        status: rawMarket.resolution.status,
        winningOutcomeId: rawMarket.resolution.winningOutcomeId,
        payouts: rawMarket.resolution.payouts.map((payout) => ({ outcomeId: payout.outcomeId, payout: atomsToVusd(payout.payoutAtoms) })),
        evidence: resolutionEvidence,
        sourceUrl: rawMarket.resolution.sourceUrl,
        proposedAt: rawMarket.resolution.proposedAt,
        confirmedAt: rawMarket.resolution.confirmedAt,
        disputeStatus: rawMarket.resolution.disputeStatus,
        compensation: atomsToVusd(rawMarket.resolution.compensationAtoms),
        compensatedAt: rawMarket.resolution.compensatedAt,
      } : null,
      priceHistory: Object.fromEntries(summary.outcomes.map((outcome) => [outcome.id, []])),
      orderBooks: Object.fromEntries(summary.outcomes.map((outcome) => {
        const liveBook = bookByOutcome.get(outcome.id);
        return [outcome.id, {
          bids: mapBookLevels(liveBook?.bids ?? []),
          asks: mapBookLevels(liveBook?.asks ?? []),
        }];
      })),
      recentTrades: rawMarket.recentTrades.map((trade) => {
        const quantity = trade.quantity ?? trade.qty;
        if (quantity === undefined) throw new Error(`Recent trade ${trade.id} has no quantity.`);
        return {
          id: trade.id,
          outcomeId: trade.outcomeId,
          price: atomsToVusd(trade.priceAtoms),
          quantity,
          at: trade.createdAt,
        };
      }),
    };
  }

  async getPortfolio(): Promise<PortfolioSnapshot> {
    const locale = await getServerLocale();
    const [user, wallet, positions, orders, fills, ledger] = await Promise.all([
      this.request<BackendAuthenticatedUser>("/auth/me", true),
      this.request<BackendWallet>("/account/wallet", true),
      this.request<BackendPosition[]>("/account/portfolio", true),
      this.request<BackendOrder[]>("/account/orders?take=200", true),
      this.request<BackendFill[]>("/account/fills?take=200", true),
      this.request<BackendLedgerEntry[]>("/account/ledger?take=200", true),
    ]);
    const mappedPositions = positions.map((position) => {
      return {
        id: position.outcomeId,
        marketId: position.marketId,
        marketSlug: position.marketSlug,
        marketTitle: localizeKnownMarketTitle(position.marketTitle, locale),
        outcome: localizeKnownOutcomeTitle(position.outcomeTitle, locale),
        probability: Math.round(position.markPriceAtoms / 100),
        quantity: position.quantity,
        averagePrice: atomsToVusd(position.averageEntryAtoms),
        currentValue: atomsToVusd(position.markValueAtoms),
        pnl: atomsToVusd(position.markValueAtoms - position.costBasisAtoms + position.realizedPnlAtoms),
        closesAt: position.closesAt,
        color: OUTCOME_COLORS[position.outcomeSortOrder % OUTCOME_COLORS.length],
      };
    });
    const mapOrderStatus = (status: string): AccountOrderStatus => {
      switch (status.toLocaleLowerCase("en")) {
        case "open": return "open";
        case "partiallyfilled": return "partially_filled";
        case "filled": return "filled";
        case "cancelled": return "cancelled";
        case "rejected": return "rejected";
        case "expired": return "expired";
        default: return "cancelled";
      }
    };
    const orderHistory: AccountOrder[] = orders.map((order) => {
      return {
        id: order.id,
        marketId: order.marketId,
        marketSlug: order.marketSlug,
        marketTitle: localizeKnownMarketTitle(order.marketTitle, locale),
        outcome: localizeKnownOutcomeTitle(order.outcomeTitle, locale),
        side: order.side === "Sell" ? "sell" : "buy",
        price: atomsToVusd(order.limitPriceAtoms),
        filled: order.filledQuantity,
        quantity: order.quantity,
        createdAt: order.createdAt,
        status: mapOrderStatus(order.status),
        timeInForce: order.timeInForce === "ImmediateOrCancel" ? "IOC" : "GTC",
        remaining: order.remainingQuantity,
        closedAt: order.closedAt,
      };
    });
    const mappedOrders: OpenOrder[] = orderHistory.filter((order) => order.status === "open" || order.status === "partially_filled");
    const mappedTrades: AccountTrade[] = fills.map((fill) => ({
      id: fill.id,
      marketId: fill.marketId,
      marketSlug: fill.marketSlug,
      marketTitle: localizeKnownMarketTitle(fill.marketTitle, locale),
      outcome: localizeKnownOutcomeTitle(fill.outcomeTitle, locale),
      side: fill.side === "Sell" ? "sell" : "buy",
      price: atomsToVusd(fill.priceAtoms),
      quantity: fill.quantity,
      total: atomsToVusd(fill.grossAtoms),
      isMaker: fill.isMaker,
      createdAt: fill.createdAt,
    }));
    const balanceHistory: BalanceMovement[] = ledger.map((entry) => ({
      id: entry.id,
      type: entry.type,
      bucket: entry.bucket.toLocaleLowerCase("en") as BalanceMovement["bucket"],
      amount: atomsToVusd(entry.amountAtoms),
      reference: entry.reference,
      createdAt: entry.createdAt,
    }));
    const positionsValue = mappedPositions.reduce((sum, position) => sum + position.currentValue, 0);
    const availableBalance = atomsToVusd(wallet.availableAtoms);
    const reservedBalance = atomsToVusd(wallet.reservedAtoms);
    const totalValue = availableBalance + reservedBalance + positionsValue;

    return {
      handle: user.handle,
      displayName: user.displayName,
      avatarUrl: user.avatarUrl,
      bio: user.bio ?? "",
      isPublic: user.isPublic ?? true,
      availableBalance,
      reservedBalance,
      portfolioValue: totalValue,
      positionsPnl: mappedPositions.reduce((sum, position) => sum + position.pnl, 0),
      pnlChange30d: null,
      positions: mappedPositions,
      orders: mappedOrders,
      orderHistory,
      trades: mappedTrades,
      balanceHistory,
      equityCurve: [],
    };
  }

  async getLeaderboard(period: LeaderboardPeriod = "month"): Promise<{ season: Season; entries: LeaderboardEntry[] }> {
    const locale = await getServerLocale();
    const payload = await this.request<BackendLeaderboard>(`/leaderboard?period=${period}`);
    return mapLeaderboard(payload, locale);
  }

  async getPublicProfile(handle: string) {
    const locale = await getServerLocale();
    let payload: BackendPublicProfile;
    try {
      payload = await this.request<BackendPublicProfile>(`/profiles/${encodeURIComponent(handle)}`);
    } catch (error) {
      if (error instanceof BackendApiError && error.status === 404) return null;
      throw error;
    }
    const score = atomsToVusd(payload.stats.scoreAtoms);
    return {
      handle: payload.handle,
      displayName: payload.displayName,
      initials: initialsFor(payload.displayName, locale),
      avatarUrl: payload.avatarUrl,
      bio: payload.bio,
      joinedAt: payload.joinedAt,
      rank: payload.stats.rank,
      score,
      settledPnl: atomsToVusd(payload.stats.realizedPnlAtoms),
      volume: score,
      accuracy: payload.stats.accuracyBps / 100,
      marketsTraded: payload.stats.settledMarkets,
      streak: 0,
      favoriteCategory: "",
      equityCurve: [],
      recentCalls: payload.recentMarkets.map((market, index) => {
        const pnlAtoms = market.pnlAtoms ?? market.realizedPnlAtoms ?? 0;
        const normalizedResult = market.result?.toLocaleLowerCase("en") ?? "";
        const won = market.won ?? (normalizedResult.includes("won") || normalizedResult.includes("win") || pnlAtoms > 0);
        return {
          id: market.id ?? market.marketId ?? `${payload.handle}-${index}`,
          title: localizeKnownMarketTitle(market.marketTitle ?? market.title ?? pick(locale, "Завершённый рынок", "Settled market"), locale),
          outcome: localizeKnownOutcomeTitle(market.outcomeTitle ?? market.outcome ?? "—", locale),
          result: won ? "won" as const : "lost" as const,
          pnl: atomsToVusd(pnlAtoms),
          resolvedAt: market.resolvedAt ?? market.settledAt ?? payload.joinedAt,
          marketSlug: market.marketSlug,
        };
      }),
    };
  }
}

class LocalPredictionMarketAdapter implements PredictionMarketApi {
  private async locale() { return getServerLocale(); }

  private localizeMarket<T extends MarketSummary>(market: T, locale: Locale): T {
    if (locale === "ru" || market.kind !== "price_direction") return market;
    const symbol = /btc/i.test(market.slug) ? "BTC/USDT" : /eth/i.test(market.slug) ? "ETH/USDT" : "Crypto";
    return {
      ...market,
      eyebrow: `${symbol} · 1 hour · Binance Spot`,
      title: `Will the ${symbol} closing price be higher than its opening price over the observation hour?`,
      outcomes: market.outcomes.map((outcome) => ({
        ...outcome,
        label: outcome.id.includes("not-up") ? "No / NOT_UP" : "Yes / UP",
        shortLabel: outcome.id.includes("not-up") ? "No / NOT_UP" : "Yes / UP",
      })),
    };
  }

  async getHome() {
    const locale = await this.locale();
    if (locale === "ru") return homeSnapshot;
    const markets = homeSnapshot.markets.map((market) => this.localizeMarket(market, locale));
    return {
      ...homeSnapshot,
      categories: homeSnapshot.categories.map((category) => ({
        ...category,
        label: category.slug === "all" ? "All markets" : category.slug === "crypto" ? "Crypto · 1 hour" : category.label,
      })),
      markets,
      pulse: markets.slice(0, 2).map((market) => ({
        id: market.id,
        label: market.eyebrow.replace(" · Binance Spot", ""),
        value: market.outcomes[0].probability,
        change: market.outcomes[0].change24h,
        slug: market.slug,
      })),
    };
  }

  async getMarket(slug: string) {
    const market = marketDetails[slug];
    if (!market) return null;
    const locale = await this.locale();
    const localized = this.localizeMarket(market, locale);
    if (locale === "ru") return localized;
    return {
      ...localized,
      eventTitle: `${localized.reference?.symbol.replace("-", "/") ?? "Crypto"} · hourly market`,
      description: "Trading ends before the observed hour begins. UP wins only when the final Binance Spot closing price is strictly higher than the opening price; a tie means NOT_UP wins.",
      rules: [
        "The observation period above is shown in your browser’s time zone.",
        `Source: the final Binance Spot one-hour candle for ${localized.reference?.symbol.replace("-", "") ?? "the selected symbol"}, verified by a repeated request.`,
        "UP wins when close > open. NOT_UP wins when close <= open.",
        "A five-minute review window follows the preliminary result.",
      ],
      sourceUrlLabel: "Two matching confirmations for the exact one-hour interval",
    };
  }

  async getMarketById(id: string) {
    const market = Object.values(marketDetails).find((item) => item.id === id);
    return market ? this.getMarket(market.slug) : null;
  }

  async getPortfolio() {
    const locale = await this.locale();
    if (locale === "ru") return portfolio;
    return {
      ...portfolio,
      positions: portfolio.positions.map((item) => ({ ...item, marketTitle: localizeKnownMarketTitle(item.marketTitle, locale), outcome: localizeKnownOutcomeTitle(item.outcome, locale) })),
      orders: portfolio.orders.map((item) => ({ ...item, marketTitle: localizeKnownMarketTitle(item.marketTitle, locale), outcome: localizeKnownOutcomeTitle(item.outcome, locale) })),
      orderHistory: portfolio.orderHistory.map((item) => ({ ...item, marketTitle: localizeKnownMarketTitle(item.marketTitle, locale), outcome: localizeKnownOutcomeTitle(item.outcome, locale) })),
      trades: portfolio.trades.map((item) => ({ ...item, marketTitle: localizeKnownMarketTitle(item.marketTitle, locale), outcome: localizeKnownOutcomeTitle(item.outcome, locale) })),
    };
  }

  async getLeaderboard() {
    const locale = await this.locale();
    return {
      season: locale === "en" ? { ...activeSeason, label: "Closed pilot · August 2026", prizeLabel: "Pilot reputation" } : activeSeason,
      entries: leaderboardEntries,
    };
  }
  async getPublicProfile(handle: string) {
    const profile = profiles[handle.toLowerCase()];
    if (!profile) return null;
    const locale = await this.locale();
    if (locale === "ru") return profile;
    return {
      ...profile,
      favoriteCategory: profile.favoriteCategory === "Крипто · 1 час" ? "Crypto · 1 hour" : profile.favoriteCategory,
      recentCalls: profile.recentCalls.map((call) => ({
        ...call,
        title: localizeKnownMarketTitle(call.title, locale),
        outcome: localizeKnownOutcomeTitle(call.outcome, locale),
      })),
    };
  }
}

const internalApiBaseUrl = process.env.INTERNAL_API_BASE_URL?.trim();
const webMockMode = !internalApiBaseUrl && (
  process.env.WEB_MOCK_MODE?.trim().toLocaleLowerCase("en") === "true" ||
  process.env.NODE_ENV !== "production"
);
const unavailablePredictionMarketApi = new Proxy({} as PredictionMarketApi, {
  get: () => async () => {
    throw new Error("INTERNAL_API_BASE_URL is required when web mock mode is disabled.");
  },
});

export const isLiveApiConfigured = Boolean(internalApiBaseUrl);
export const predictionMarketApi: PredictionMarketApi = internalApiBaseUrl
  ? new HttpPredictionMarketAdapter(internalApiBaseUrl)
  : webMockMode
    ? new LocalPredictionMarketAdapter()
    : unavailablePredictionMarketApi;
