import type {
  Category,
  DiscoveryEvent,
  HomeSnapshot,
  LeaderboardEntry,
  MarketDetail,
  MarketSummary,
  PortfolioSnapshot,
  PublicProfile,
  Season,
} from "./types";
import {
  economicReleaseDescription,
  economicReleaseEventTitle,
  economicReleaseEyebrow,
  economicReleaseRules,
  economicReleaseTitle,
  type EconomicReleaseFacts,
} from "./economic-release-copy";

const categories: Category[] = [
  { id: "all", slug: "all", label: "Все рынки", count: 5 },
  { id: "crypto", slug: "crypto", label: "Крипто · 1 час", count: 2 },
  { id: "economy", slug: "economy", label: "Экономика", count: 3 },
];

const generatedAtMs = Date.now();
const currentUtcHour = new Date(generatedAtMs);
currentUtcHour.setUTCMinutes(0, 0, 0);
const firstWindowStartMs = currentUtcHour.getTime();
const hourMs = 60 * 60 * 1_000;
const tradingMs = (hourMs * 7) / 10;
const isoAt = (milliseconds: number) => new Date(milliseconds).toISOString();
const currentStatus = generatedAtMs < firstWindowStartMs + hourMs ? "open" as const : "closed" as const;

const marketSeed = [
  { id: "m-btc-current", symbol: "BTC", strike: 118_500, start: isoAt(firstWindowStartMs), end: isoAt(firstWindowStartMs + hourMs), probability: 57, status: currentStatus, volume: 6_849, traders: 512 },
  { id: "m-eth-current", symbol: "ETH", strike: 3_500, start: isoAt(firstWindowStartMs), end: isoAt(firstWindowStartMs + hourMs), probability: 48, status: currentStatus, volume: 4_280, traders: 376 },
];

function createBook(center: number) {
  const probability = center / 100;
  return {
    bids: [1, 2, 3, 4, 5].map((delta, index) => ({
      price: Number((probability - delta / 100).toFixed(2)),
      quantity: [68, 112, 84, 195, 73][index],
      total: [68, 180, 264, 459, 532][index],
    })),
    asks: [1, 2, 3, 4, 5].map((delta, index) => ({
      price: Number((probability + delta / 100).toFixed(2)),
      quantity: [74, 98, 136, 61, 184][index],
      total: [74, 172, 308, 369, 553][index],
    })),
  };
}

const marketSummaries: MarketSummary[] = marketSeed.map((seed, index) => ({
  id: seed.id,
  slug: `${seed.symbol.toLowerCase()}-usdt-${seed.start.slice(0, 13).replace(/[-T]/g, "")}`,
  eventId: `e-${seed.id}`,
  eyebrow: `${seed.symbol}/USDT · 1 час · Binance Spot`,
  title: `Будет ли цена ${seed.symbol}/USDT выше ${seed.strike.toLocaleString("ru-RU")} USDT через 1 час?`,
  category: "crypto",
  kind: "price_direction",
  status: seed.status,
  opensAt: seed.start,
  closesAt: seed.end,
  tradingClosesAt: isoAt(Date.parse(seed.start) + tradingMs),
  acceptsOrders: seed.status === "open" && generatedAtMs < Date.parse(seed.start) + tradingMs,
  featured: index === 0,
  outcomes: [
    { id: `${seed.id}-up`, label: "Да", shortLabel: "Да", probability: seed.probability, change24h: index < 2 ? (index === 0 ? 4.1 : -1.8) : null, color: "#c9ff65" },
    { id: `${seed.id}-not-up`, label: "Нет", shortLabel: "Нет", probability: 100 - seed.probability, change24h: index < 2 ? (index === 0 ? -4.1 : 1.8) : null, color: "#ff7b72" },
  ],
  volume: seed.volume,
  traders: seed.traders,
  liquidity: index < 2 ? 1_843 : 0,
  sparkline: index < 2 ? [49, 52, 51, 50, 54, 53, 56, seed.probability] : [],
}));

const historyTimes = [-120, -105, -90, -75, -60, -45, -30, -8]
  .map((minutes) => isoAt(generatedAtMs + minutes * 60 * 1_000));

const marketDetails: Record<string, MarketDetail> = Object.fromEntries(marketSummaries.map((market, marketIndex) => {
  const seed = marketSeed[marketIndex];
  const up = market.outcomes[0];
  const down = market.outcomes[1];
  const upHistory = [49, 52, 51, 50, 54, 53, 56, up.probability];
  const detail: MarketDetail = {
    ...market,
    eventTitle: `${seed.symbol}/USDT · часовой рынок`,
    description: `Цена ${seed.symbol}/USDT фиксируется в момент создания маркета и не изменяется. Контракт «Да / UP» выигрывает, только если итоговая цена Binance Spot строго выше ${seed.strike.toLocaleString("ru-RU")} USDT; при равенстве или более низкой цене выигрывает «Нет / NOT_UP». Приём ставок закрывается после 70% периода.`,
    rules: [
      "Период наблюдения показан выше в часовом поясе вашего браузера.",
      `Источник: окончательная часовая свеча Binance Spot ${seed.symbol}USDT, подтверждённая повторным запросом.`,
      `Зафиксированная цена ${seed.strike.toLocaleString("ru-RU")} USDT не изменяется. Если итоговая цена строго выше — выигрывает «Да / UP». Если итоговая цена ниже или равна — выигрывает «Нет / NOT_UP».`,
      "Приём ставок закрывается после 70% периода. После предварительного результата действует окно оспаривания 5 минут.",
    ],
    sourceLabel: `Binance Spot · ${seed.symbol}USDT · 1h`,
    sourceUrlLabel: "Два совпадающих подтверждения точного часового интервала",
    reference: { provider: "binance", symbol: `${seed.symbol}-USDT`, interval: "1h" },
    observationStartsAt: seed.start,
    observationEndsAt: seed.end,
    challengeWindowMinutes: 5,
    resolvedAt: seed.end,
    resolution: null,
    priceHistory: {
      [up.id]: historyTimes.map((at, index) => ({ at, value: upHistory[index] })),
      [down.id]: historyTimes.map((at, index) => ({ at, value: 100 - upHistory[index] })),
    },
    orderBooks: {
      [up.id]: market.status === "open" ? createBook(up.probability) : { bids: [], asks: [] },
      [down.id]: market.status === "open" ? createBook(down.probability) : { bids: [], asks: [] },
    },
    recentTrades: market.status === "open" ? [
      { id: `${market.id}-t1`, outcomeId: up.id, side: "buy", price: up.probability / 100, quantity: 18, at: isoAt(generatedAtMs - 2 * 60 * 1_000) },
      { id: `${market.id}-t2`, outcomeId: up.id, side: "sell", price: (up.probability - 1) / 100, quantity: 25, at: isoAt(generatedAtMs - 3 * 60 * 1_000) },
      { id: `${market.id}-t3`, outcomeId: down.id, side: "buy", price: down.probability / 100, quantity: 14, at: isoAt(generatedAtMs - 4 * 60 * 1_000) },
    ] : [],
  };
  return [market.slug, detail];
}));

export const leaderboardEntries: LeaderboardEntry[] = [
  { rank: 1, handle: "northstar", displayName: "Полярная звезда", initials: "ПЗ", score: 487.2, volume: 8_249, accuracy: 71, streak: 9 },
  { rank: 2, handle: "quietalpha", displayName: "Quiet Alpha", initials: "QA", score: 413.6, volume: 6_934, accuracy: 68, streak: 7 },
  { rank: 3, handle: "arcticfox", displayName: "Алексей Лисов", initials: "АЛ", score: 275.8, volume: 4_689, accuracy: 62, streak: 5, isCurrentUser: true },
];

export const activeSeason: Season = {
  id: "season-pilot-26",
  label: "Закрытый пилот · Август 2026",
  startsAt: "2026-08-01T00:00:00.000Z",
  endsAt: "2026-08-31T23:59:59.000Z",
  status: "active",
  prizeLabel: "Репутация внутри пилота",
};

const primaryMarket = marketSummaries[0];
const primaryUp = primaryMarket.outcomes[0];
const portfolio: PortfolioSnapshot = {
  handle: "arcticfox",
  displayName: "Алексей Лисов",
  avatarUrl: null,
  bio: "Тестирую краткосрочные крипторынки и записываю основания каждого решения.",
  isPublic: true,
  availableBalance: 9_950.54,
  reservedBalance: 18.72,
  portfolioValue: 10_004.6,
  positionsPnl: 4.6,
  pnlChange30d: null,
  equityCurve: historyTimes.map((at, index) => ({ at, value: 10_000 + [0, -4, 2, 5, 3, 7, 6, 4.6][index] })),
  positions: [
    { id: "p1", marketId: primaryMarket.id, marketSlug: primaryMarket.slug, marketTitle: primaryMarket.title, outcome: primaryUp.label, probability: primaryUp.probability, quantity: 62, averagePrice: 0.4958, currentValue: 35.34, pnl: 4.6, closesAt: primaryMarket.closesAt, color: primaryUp.color },
  ],
  orders: [
    { id: "ord-1", marketId: primaryMarket.id, marketSlug: primaryMarket.slug, marketTitle: primaryMarket.title, outcome: primaryUp.label, side: "buy", price: 0.52, filled: 12, quantity: 48, createdAt: isoAt(generatedAtMs - 42 * 60 * 1_000) },
  ],
  orderHistory: [
    { id: "ord-1", marketId: primaryMarket.id, marketSlug: primaryMarket.slug, marketTitle: primaryMarket.title, outcome: primaryUp.label, side: "buy", price: 0.52, filled: 12, quantity: 48, remaining: 36, status: "partially_filled", timeInForce: "GTC", createdAt: isoAt(generatedAtMs - 42 * 60 * 1_000), closedAt: null },
    { id: "ord-0", marketId: primaryMarket.id, marketSlug: primaryMarket.slug, marketTitle: primaryMarket.title, outcome: primaryUp.label, side: "buy", price: 0.49, filled: 50, quantity: 50, remaining: 0, status: "filled", timeInForce: "IOC", createdAt: isoAt(generatedAtMs - 68 * 60 * 1_000), closedAt: isoAt(generatedAtMs - 68 * 60 * 1_000) },
  ],
  trades: [
    { id: "fill-1", marketId: primaryMarket.id, marketSlug: primaryMarket.slug, marketTitle: primaryMarket.title, outcome: primaryUp.label, side: "buy", price: 0.49, quantity: 50, total: 24.5, isMaker: false, createdAt: isoAt(generatedAtMs - 68 * 60 * 1_000) },
    { id: "fill-2", marketId: primaryMarket.id, marketSlug: primaryMarket.slug, marketTitle: primaryMarket.title, outcome: primaryUp.label, side: "buy", price: 0.52, quantity: 12, total: 6.24, isMaker: true, createdAt: isoAt(generatedAtMs - 42 * 60 * 1_000 + 10_000) },
  ],
  balanceHistory: [
    { id: "ledger-3", type: "Fill", bucket: "reserved", amount: -6.24, reference: "fill:fill-2", createdAt: isoAt(generatedAtMs - 42 * 60 * 1_000 + 10_000) },
    { id: "ledger-2", type: "OrderReserve", bucket: "reserved", amount: 24.96, reference: "reserve:ord-1", createdAt: isoAt(generatedAtMs - 42 * 60 * 1_000) },
    { id: "ledger-1", type: "Grant", bucket: "available", amount: 10_000, reference: "welcome-grant", createdAt: "2026-08-01T10:00:00.000Z" },
  ],
};

const profiles: Record<string, PublicProfile> = Object.fromEntries(leaderboardEntries.map((entry) => [entry.handle, {
  handle: entry.handle,
  displayName: entry.displayName,
  initials: entry.initials,
  avatarUrl: entry.avatarUrl,
  bio: entry.handle === "arcticfox" ? portfolio.bio : "Участник закрытого пилота Qanta.",
  joinedAt: "2026-08-01T00:00:00.000Z",
  rank: entry.rank,
  score: entry.score,
  settledPnl: entry.score,
  volume: entry.volume,
  accuracy: entry.accuracy,
  marketsTraded: 18 - entry.rank,
  streak: entry.streak,
  favoriteCategory: "Крипто · 1 час",
  equityCurve: portfolio.equityCurve,
  recentCalls: [],
}]));

// One mock economic release publishes the same three variant markets the automation creates, so mock mode
// exercises the same public model as the live adapter.
const economicPublishMs = firstWindowStartMs + 3 * hourMs + 30 * 60 * 1_000;
const economicClosesMs = economicPublishMs - 5 * 60 * 1_000;
const economicFactsBase = {
  country: "US",
  eventName: "CPI y/y",
  eventType: "InflationCpiYoY",
  publishTime: isoAt(economicPublishMs),
  forecastValueRaw: "2.6%",
  previousValueRaw: "2.4%",
  actualValueRaw: null,
  result: null,
  epsilon: 0.05,
} satisfies Omit<EconomicReleaseFacts, "variant">;

const economicEventId = "e-econ-mock-cpiyy";

const economicVariantSeed = [
  { variant: "Increase" as const, probability: 60, volume: 1_920, traders: 148 },
  { variant: "Decrease" as const, probability: 20, volume: 1_140, traders: 96 },
  { variant: "Unchanged" as const, probability: 20, volume: 640, traders: 71 },
];

const economicStatus = generatedAtMs < economicClosesMs ? "open" as const : "closed" as const;

const economicSummaries: MarketSummary[] = economicVariantSeed.map((seed) => {
  const facts: EconomicReleaseFacts = { ...economicFactsBase, variant: seed.variant };
  const id = `m-econ-${seed.variant.toLowerCase()}`;
  return {
    id,
    slug: `econ-mock-cpiyy-${seed.variant.toLowerCase()}`,
    eventId: economicEventId,
    eyebrow: ["Экономика", economicReleaseEyebrow(facts, "ru")].join(" · "),
    title: economicReleaseTitle(facts, "ru"),
    category: "economy",
    kind: "economic_release",
    status: economicStatus,
    opensAt: isoAt(firstWindowStartMs),
    closesAt: isoAt(economicClosesMs),
    tradingClosesAt: null,
    acceptsOrders: economicStatus === "open",
    outcomes: [
      { id: `${id}-yes`, label: "Да", shortLabel: "Да", probability: seed.probability, change24h: null, color: "#c9ff65" },
      { id: `${id}-no`, label: "Нет", shortLabel: "Нет", probability: 100 - seed.probability, change24h: null, color: "#ff7b72" },
    ],
    volume: seed.volume,
    traders: seed.traders,
    liquidity: 920,
    sparkline: [],
    economicRelease: facts,
  };
});

const economicDetails: Record<string, MarketDetail> = Object.fromEntries(economicSummaries.map((market) => {
  const facts = market.economicRelease!;
  const yes = market.outcomes[0];
  const no = market.outcomes[1];
  const detail: MarketDetail = {
    ...market,
    eventTitle: economicReleaseEventTitle(facts, "ru"),
    description: economicReleaseDescription(facts, "ru"),
    rules: economicReleaseRules(facts, market.closesAt, "ru"),
    sourceLabel: "ForexFactory · CPI y/y · release",
    sourceUrlLabel: "Два совпадающих подтверждения календаря",
    reference: { provider: "forexfactory", symbol: "mock-cpiyy", interval: "release" },
    observationStartsAt: market.closesAt,
    observationEndsAt: facts.publishTime,
    challengeWindowMinutes: 5,
    resolvedAt: facts.publishTime,
    resolution: null,
    priceHistory: {
      [yes.id]: historyTimes.map((at) => ({ at, value: yes.probability })),
      [no.id]: historyTimes.map((at) => ({ at, value: no.probability })),
    },
    orderBooks: {
      [yes.id]: market.status === "open" ? createBook(yes.probability) : { bids: [], asks: [] },
      [no.id]: market.status === "open" ? createBook(no.probability) : { bids: [], asks: [] },
    },
    recentTrades: [],
  };
  return [market.slug, detail];
}));

for (const [slug, detail] of Object.entries(economicDetails)) marketDetails[slug] = detail;

const discoveryEvents: DiscoveryEvent[] = [
  ...marketSeed.map((seed) => ({
    id: `e-${seed.id}`,
    title: `${seed.symbol}/USDT`,
    grouping: "none" as const,
    seriesKey: `crypto-hourly:${seed.symbol}-USDT`,
    marketCount: 1,
  })),
  {
    id: economicEventId,
    title: "US CPI y/y",
    grouping: "mutually_exclusive" as const,
    seriesKey: "econ:mock:US:cpi-y-y",
    marketCount: economicVariantSeed.length,
  },
];

export const homeSnapshot: HomeSnapshot = {
  categories,
  markets: [...marketSummaries, ...economicSummaries],
  events: discoveryEvents,
  platformStats: { volume24h: 14_829, openMarkets: 5, tradersOnline: 84 },
  pulse: marketSummaries.slice(0, 2).map((market) => ({
    id: market.id,
    label: market.eyebrow.replace(" · Binance Spot", ""),
    value: market.outcomes[0].probability,
    change: market.outcomes[0].change24h,
    slug: market.slug,
  })),
  leaderboard: leaderboardEntries,
};

export { marketDetails, portfolio, profiles };
