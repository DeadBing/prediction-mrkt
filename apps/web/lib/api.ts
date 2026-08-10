import "server-only";

import { cookies } from "next/headers";
import { activeSeason, homeSnapshot, leaderboardEntries, marketDetails, portfolio, profiles } from "./mock-data";
import type {
  Category,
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

const ATOMS_PER_CREDIT = 100;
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

function atomsToCredits(value: number): number {
  return value / ATOMS_PER_CREDIT;
}

function probabilityFromOutcome(outcome: BackendOutcome): number {
  const marketPrice = outcome.lastPriceAtoms
    ?? (outcome.bestBidAtoms !== null && outcome.bestAskAtoms !== null
      ? (outcome.bestBidAtoms + outcome.bestAskAtoms) / 2
      : outcome.bestBidAtoms ?? outcome.bestAskAtoms ?? outcome.initialProbabilityBps);
  return Math.max(0, Math.min(100, Math.round(atomsToCredits(marketPrice))));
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

function mapOutcome(outcome: BackendOutcome, index: number): Outcome {
  return {
    id: outcome.outcomeId,
    label: outcome.title,
    shortLabel: outcome.title,
    probability: probabilityFromOutcome(outcome),
    change24h: null,
    color: OUTCOME_COLORS[index % OUTCOME_COLORS.length],
  };
}

function mapMarketSummary(market: BackendMarket, context: MarketMappingContext): MarketSummary {
  const predictionEvent = context.events.get(market.eventId);
  const category = predictionEvent ? context.categories.get(predictionEvent.categoryId) : undefined;
  const template = market.template;
  const outcomes = market.outcomes.map(mapOutcome);
  return {
    id: market.id,
    slug: market.slug,
    eyebrow: [category?.title, template === "PriceDirection" ? "авто-маркет" : predictionEvent?.title].filter(Boolean).join(" · "),
    title: market.title,
    category: category?.slug ?? "other",
    kind: mapMarketKind(template),
    status: mapMarketStatus(market.status),
    closesAt: market.closesAt,
    outcomes,
    volume: atomsToCredits(market.volumeAtoms),
    traders: market.traderCount,
    liquidity: atomsToCredits(market.liquidityAtoms),
    featured: context.featuredIds?.has(market.id) ?? false,
    sparkline: [],
  };
}

function mapBookLevels(levels: BackendBookLevel[]): OrderBookLevel[] {
  let cumulative = 0;
  return levels.map((level) => {
    cumulative += level.quantity;
    return {
      price: atomsToCredits(level.priceAtoms),
      quantity: level.quantity,
      total: cumulative,
    };
  });
}

function initialsFor(displayName: string): string {
  return displayName
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map((part) => part[0]?.toLocaleUpperCase("ru") ?? "")
    .join("") || "?";
}

function mapLeaderboard(payload: BackendLeaderboard): { season: Season; entries: LeaderboardEntry[] } {
  const now = Date.now();
  return {
    season: {
      id: payload.season.id,
      label: payload.season.title,
      startsAt: payload.season.startsAt,
      endsAt: payload.season.endsAt,
      status: payload.season.endsAt && new Date(payload.season.endsAt).getTime() < now ? "finished" : "active",
      prizeLabel: "Рейтинг по рассчитанным рынкам",
    },
    entries: payload.entries.map((entry) => ({
      rank: entry.rank,
      handle: entry.handle,
      displayName: entry.displayName,
      initials: initialsFor(entry.displayName),
      avatarUrl: entry.avatarUrl,
      score: atomsToCredits(entry.scoreAtoms),
      volume: atomsToCredits(entry.realizedPnlAtoms),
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
    const [{ home, categories, events, markets, context }, leaderboard] = await Promise.all([
      this.getCatalogContext(),
      this.getLeaderboard("week"),
    ]);
    const featuredOrder = new Map(home.featuredMarkets.map((market, index) => [market.id, index]));
    const featured = markets
      .filter((market) => featuredOrder.has(market.id) && mapMarketStatus(market.status) === "open")
      .sort((left, right) => (featuredOrder.get(left.id) ?? 0) - (featuredOrder.get(right.id) ?? 0));
    const visibleMarkets = featured.length > 0 ? featured : markets.filter((market) => mapMarketStatus(market.status) === "open");
    const mappedMarkets = visibleMarkets.map((market) => mapMarketSummary(market, context));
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
      .map((category) => ({ id: category.id, slug: category.slug, label: category.title, count: countByCategory.get(category.id) ?? 0 }));

    return {
      categories: [{ id: "all", slug: "all", label: "Все рынки", count: mappedMarkets.length }, ...mappedCategories],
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
    const [categories, events] = await Promise.all([
      this.request<BackendCategory[]>("/catalog/categories"),
      this.request<BackendEvent[]>("/catalog/events"),
    ]);
    const context: MarketMappingContext = {
      events: new Map(events.map((event) => [event.id, event])),
      categories: new Map(categories.map((category) => [category.id, category])),
    };
    const book = await this.request<BackendBook>(`/markets/${rawMarket.id}/book`);
    const summary = mapMarketSummary(rawMarket, context);
    const predictionEvent = events.find((event) => event.id === rawMarket.eventId);
    const category = predictionEvent ? categories.find((item) => item.id === predictionEvent.categoryId) : undefined;
    const bookByOutcome = new Map(book.outcomes.map((outcome) => [outcome.id, outcome]));
    const rules = rawMarket.rules.split(/\r?\n(?:\s*\r?\n)*/).map((rule) => rule.trim()).filter(Boolean);
    const provider = rawMarket.sourceProvider?.toLocaleLowerCase("en") === "coinbase"
      ? "Coinbase"
      : rawMarket.sourceProvider;
    const sourceParts = [provider, rawMarket.sourceSymbol, rawMarket.sourceInterval].filter(Boolean);

    return {
      ...summary,
      eventTitle: predictionEvent?.title ?? category?.title ?? "Рынок прогнозов",
      description: predictionEvent?.description ?? "Описание события не указано.",
      rules,
      sourceLabel: sourceParts.length > 0 ? sourceParts.join(" · ") : "Источник определяется условиями рынка",
      sourceUrlLabel: sourceParts.length > 0 ? "Параметры источника зафиксированы" : "Источник описан в условиях",
      resolvedAt: rawMarket.expectedResolutionAt ?? rawMarket.closesAt,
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
          price: atomsToCredits(trade.priceAtoms),
          quantity,
          at: trade.createdAt,
        };
      }),
    };
  }

  async getPortfolio(): Promise<PortfolioSnapshot> {
    const [user, wallet, positions, orders] = await Promise.all([
      this.request<BackendAuthenticatedUser>("/auth/me", true),
      this.request<BackendWallet>("/account/wallet", true),
      this.request<BackendPosition[]>("/account/portfolio", true),
      this.request<BackendOrder[]>("/account/orders?take=200", true),
    ]);
    const mappedPositions = positions.map((position) => {
      return {
        id: position.outcomeId,
        marketId: position.marketId,
        marketSlug: position.marketSlug,
        marketTitle: position.marketTitle,
        outcome: position.outcomeTitle,
        probability: Math.round(atomsToCredits(position.markPriceAtoms)),
        quantity: position.quantity,
        averagePrice: atomsToCredits(position.averageEntryAtoms),
        currentValue: atomsToCredits(position.markValueAtoms),
        pnl: atomsToCredits(position.markValueAtoms - position.costBasisAtoms + position.realizedPnlAtoms),
        closesAt: position.closesAt,
        color: OUTCOME_COLORS[position.outcomeSortOrder % OUTCOME_COLORS.length],
      };
    });
    const activeStatuses = new Set(["Open", "PartiallyFilled"]);
    const mappedOrders: OpenOrder[] = orders.filter((order) => activeStatuses.has(order.status)).map((order) => {
      return {
        id: order.id,
        marketId: order.marketId,
        marketSlug: order.marketSlug,
        marketTitle: order.marketTitle,
        outcome: order.outcomeTitle,
        side: order.side === "Sell" ? "sell" : "buy",
        price: atomsToCredits(order.limitPriceAtoms),
        filled: order.filledQuantity,
        quantity: order.quantity,
        createdAt: order.createdAt,
      };
    });
    const positionsValue = mappedPositions.reduce((sum, position) => sum + position.currentValue, 0);
    const totalValue = Number(wallet.availableCredits) + Number(wallet.reservedCredits) + positionsValue;

    return {
      handle: user.handle,
      displayName: user.displayName,
      avatarUrl: user.avatarUrl,
      bio: user.bio ?? "",
      isPublic: user.isPublic ?? true,
      availableBalance: Number(wallet.availableCredits),
      reservedBalance: Number(wallet.reservedCredits),
      portfolioValue: totalValue,
      positionsPnl: mappedPositions.reduce((sum, position) => sum + position.pnl, 0),
      pnlChange30d: null,
      positions: mappedPositions,
      orders: mappedOrders,
      equityCurve: [],
    };
  }

  async getLeaderboard(period: LeaderboardPeriod = "month"): Promise<{ season: Season; entries: LeaderboardEntry[] }> {
    const payload = await this.request<BackendLeaderboard>(`/leaderboard?period=${period}`);
    return mapLeaderboard(payload);
  }

  async getPublicProfile(handle: string) {
    let payload: BackendPublicProfile;
    try {
      payload = await this.request<BackendPublicProfile>(`/profiles/${encodeURIComponent(handle)}`);
    } catch (error) {
      if (error instanceof BackendApiError && error.status === 404) return null;
      throw error;
    }
    const score = atomsToCredits(payload.stats.scoreAtoms);
    return {
      handle: payload.handle,
      displayName: payload.displayName,
      initials: initialsFor(payload.displayName),
      avatarUrl: payload.avatarUrl,
      bio: payload.bio,
      joinedAt: payload.joinedAt,
      rank: payload.stats.rank,
      score,
      settledPnl: atomsToCredits(payload.stats.realizedPnlAtoms),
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
          title: market.marketTitle ?? market.title ?? "Завершённый рынок",
          outcome: market.outcomeTitle ?? market.outcome ?? "—",
          result: won ? "won" as const : "lost" as const,
          pnl: atomsToCredits(pnlAtoms),
          resolvedAt: market.resolvedAt ?? market.settledAt ?? payload.joinedAt,
          marketSlug: market.marketSlug,
        };
      }),
    };
  }
}

class LocalPredictionMarketAdapter implements PredictionMarketApi {
  async getHome() { return homeSnapshot; }
  async getMarket(slug: string) { return marketDetails[slug] ?? null; }
  async getMarketById(id: string) { return Object.values(marketDetails).find((market) => market.id === id) ?? null; }
  async getPortfolio() { return portfolio; }
  async getLeaderboard() { return { season: activeSeason, entries: leaderboardEntries }; }
  async getPublicProfile(handle: string) { return profiles[handle.toLowerCase()] ?? null; }
}

const internalApiBaseUrl = process.env.INTERNAL_API_BASE_URL?.trim();

export const isLiveApiConfigured = Boolean(internalApiBaseUrl);
export const predictionMarketApi: PredictionMarketApi = internalApiBaseUrl
  ? new HttpPredictionMarketAdapter(internalApiBaseUrl)
  : new LocalPredictionMarketAdapter();
