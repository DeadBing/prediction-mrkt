import type {
  Category,
  DiscoveryEvent,
  HomeSnapshot,
  LeaderboardEntry,
  MarketDetail,
  MarketSummary,
  PortfolioSnapshot,
  PricePoint,
  PublicProfile,
  Season,
  WhiteLabelPreview,
} from "./types";
import {
  defaultConstructorColors,
  lightConstructorColors,
  paletteFromConstructor,
} from "./white-label";
import {
  economicReleaseDescription,
  economicReleaseEventTitle,
  economicReleaseEyebrow,
  economicReleaseRules,
  economicReleaseTitle,
  type EconomicReleaseFacts,
} from "./economic-release-copy";
import { executableBookForOutcome, marketAcceptsOrders } from "./market-trading";
import { sumVolume24h } from "./home-discovery";
import { priceChangePeriod } from "./price-change";
import {
  footballDescription,
  footballEventTitle,
  footballEyebrow,
  footballRules,
  footballTitle,
  type FootballMatchFacts,
} from "./football-copy";
import {
  naturalEarthquakeDescription,
  naturalEarthquakeEventTitle,
  naturalEarthquakeEyebrow,
  naturalEarthquakeRules,
  naturalEarthquakeTitle,
  naturalWeatherDescription,
  naturalWeatherEventTitle,
  naturalWeatherEyebrow,
  naturalWeatherRules,
  naturalWeatherTitle,
  type NaturalEarthquakeFacts,
  type NaturalWeatherFacts,
} from "./natural-copy";

const categories: Category[] = [
  { id: "all", slug: "all", label: "Все рынки", count: 15 },
  { id: "crypto", slug: "crypto", label: "Крипто · 1 час", count: 2 },
  { id: "economy", slug: "economy", label: "Экономика", count: 3 },
  { id: "natural", slug: "natural", label: "Природа", count: 4 },
  { id: "sports", slug: "sports", label: "Спорт", count: 6 },
];

const generatedAtMs = Date.now();
const currentUtcHour = new Date(generatedAtMs);
currentUtcHour.setUTCMinutes(0, 0, 0);
const firstWindowStartMs = currentUtcHour.getTime();
const hourMs = 60 * 60 * 1_000;
const tradingMs = (hourMs * 7) / 10;
const isoAt = (milliseconds: number) => new Date(milliseconds).toISOString();
// The API's price-change period: the later of opensAt and 24 hours before the read, null before the market opens.
const priceChangeSinceAt = (opensAt: string) => {
  const start = Math.max(Date.parse(opensAt), generatedAtMs - 24 * hourMs);
  return start < generatedAtMs ? isoAt(start) : null;
};
// A market that opened within the last day traded its whole volume inside the 24-hour window.
const mockVolume24h = (opensAt: string, volume: number) =>
  Date.parse(opensAt) > generatedAtMs - 24 * hourMs ? volume : Math.round(volume / 10);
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
      participantQuantity: [68, 112, 84, 195, 73][index],
      total: [68, 180, 264, 459, 532][index],
    })),
    asks: [1, 2, 3, 4, 5].map((delta, index) => ({
      price: Number((probability + delta / 100).toFixed(2)),
      quantity: [74, 98, 136, 61, 184][index],
      participantQuantity: 0,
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
    { id: `${seed.id}-up`, label: "Да", shortLabel: "Да", probability: seed.probability, priceChange: index < 2 ? (index === 0 ? 4.1 : -1.8) : null, color: "#c9ff65" },
    { id: `${seed.id}-not-up`, label: "Нет", shortLabel: "Нет", probability: 100 - seed.probability, priceChange: index < 2 ? (index === 0 ? -4.1 : 1.8) : null, color: "#ff7b72" },
  ],
  volume: seed.volume,
  volume24h: mockVolume24h(seed.start, seed.volume),
  priceChangeSince: priceChangeSinceAt(seed.start),
  traders: seed.traders,
  liquidity: index < 2 ? 1_843 : 0,
  sparkline: index < 2 ? [49, 52, 51, 50, 54, 53, 56, seed.probability] : [],
  strikePrice: seed.strike,
  reference: { provider: "binance", symbol: `${seed.symbol}-USDT`, interval: "1h" },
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
    tradingFees: { profileId: "df66000d-7404-4b4f-a000-000000000001", revision: 0, takerFeeRate: 0.04, makerFeeRate: 0, feeModel: "ProbabilityWeighted", tradingFeeRate: null },
    tradingMode: "ClassicMm", minimumOrderAtoms: 100, maximumOrderAtoms: 250_000, priceTickAtoms: 1,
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
  availableBalance: 9_949.6802,
  reservedBalance: 19.08,
  portfolioValue: 10_004.1002,
  positionsPnl: 4.1002,
  pnlChange30d: null,
  equityCurve: historyTimes.map((at, index) => ({ at, value: 10_000 + [0, -4, 2, 5, 3, 7, 6, 4.1002][index] })),
  positions: [
    { id: "p1", marketId: primaryMarket.id, marketSlug: primaryMarket.slug, marketTitle: primaryMarket.title, outcome: primaryUp.label, probability: primaryUp.probability, quantity: 62, averagePrice: 31.2398 / 62, currentValue: 35.34, pnl: 4.1002, closesAt: primaryMarket.closesAt, color: primaryUp.color },
  ],
  orders: [
    { id: "ord-1", marketId: primaryMarket.id, marketSlug: primaryMarket.slug, marketTitle: primaryMarket.title, outcome: primaryUp.label, side: "buy", price: 0.52, filled: 12, quantity: 48, createdAt: isoAt(generatedAtMs - 42 * 60 * 1_000) },
  ],
  orderHistory: [
    { id: "ord-1", marketId: primaryMarket.id, marketSlug: primaryMarket.slug, marketTitle: primaryMarket.title, outcome: primaryUp.label, side: "buy", price: 0.52, filled: 12, quantity: 48, remaining: 36, status: "partially_filled", timeInForce: "GTC", createdAt: isoAt(generatedAtMs - 42 * 60 * 1_000), closedAt: null, totalFeeAtoms: 0, fillCount: 1, fills: [{ id: "fill-2", quantity: 12, priceAtoms: 5_200, feeAtoms: 0, appliedFeeRate: 0, feeProfileId: "df66000d-7404-4b4f-a000-000000000001", feeProfileRevision: 0, isMaker: true, createdAt: isoAt(generatedAtMs - 42 * 60 * 1_000 + 10_000) }] },
    { id: "ord-0", marketId: primaryMarket.id, marketSlug: primaryMarket.slug, marketTitle: primaryMarket.title, outcome: primaryUp.label, side: "buy", price: 0.49, filled: 50, quantity: 50, remaining: 0, status: "filled", timeInForce: "IOC", createdAt: isoAt(generatedAtMs - 68 * 60 * 1_000), closedAt: isoAt(generatedAtMs - 68 * 60 * 1_000), totalFeeAtoms: 4_998, fillCount: 1, fills: [{ id: "fill-1", quantity: 50, priceAtoms: 4_900, feeAtoms: 4_998, appliedFeeRate: 0.04, feeProfileId: "df66000d-7404-4b4f-a000-000000000001", feeProfileRevision: 0, isMaker: false, createdAt: isoAt(generatedAtMs - 68 * 60 * 1_000) }] },
  ],
  trades: [
    { id: "fill-1", marketId: primaryMarket.id, marketSlug: primaryMarket.slug, marketTitle: primaryMarket.title, outcome: primaryUp.label, side: "buy", price: 0.49, quantity: 50, total: 24.5, isMaker: false, feeAtoms: 4_998, appliedFeeRate: 0.04, feeProfileId: "df66000d-7404-4b4f-a000-000000000001", feeProfileRevision: 0, createdAt: isoAt(generatedAtMs - 68 * 60 * 1_000) },
    { id: "fill-2", marketId: primaryMarket.id, marketSlug: primaryMarket.slug, marketTitle: primaryMarket.title, outcome: primaryUp.label, side: "buy", price: 0.52, quantity: 12, total: 6.24, isMaker: true, feeAtoms: 0, appliedFeeRate: 0, feeProfileId: "df66000d-7404-4b4f-a000-000000000001", feeProfileRevision: 0, createdAt: isoAt(generatedAtMs - 42 * 60 * 1_000 + 10_000) },
  ],
  balanceHistory: [
    { id: "ledger-3", type: "Fill", bucket: "reserved", amount: -6.24, reference: "fill:fill-2", createdAt: isoAt(generatedAtMs - 42 * 60 * 1_000 + 10_000) },
    { id: "ledger-2", type: "OrderReserve", bucket: "reserved", amount: 25.44, reference: "reserve:ord-1", createdAt: isoAt(generatedAtMs - 42 * 60 * 1_000) },
    { id: "ledger-fee-1", type: "TradingFee", bucket: "reserved", amount: -0.4998, reference: "fee:fill-1", createdAt: isoAt(generatedAtMs - 68 * 60 * 1_000) },
    { id: "ledger-1", type: "Grant", bucket: "available", amount: 10_000, reference: "welcome-grant", createdAt: "2026-08-01T10:00:00.000Z" },
  ],
};

const profileJoinedAt = "2026-08-01T00:00:00.000Z";
const profileSettlements: Record<string, Array<[string, number]>> = {
  northstar: [
    ["2026-08-04T12:00:00.000Z", 90],
    ["2026-08-04T12:00:00.000Z", 140],
    ["2026-08-16T18:00:00.000Z", 360],
  ],
  quietalpha: [
    ["2026-08-06T09:00:00.000Z", -20],
    ["2026-08-20T09:00:00.000Z", 250],
  ],
  arcticfox: [
    ["2026-08-08T09:00:00.000Z", 40],
    ["2026-08-12T09:00:00.000Z", 110],
  ],
};
const profileSettledAt: Record<string, string> = {
  northstar: "2026-08-28T15:00:00.000Z",
  quietalpha: "2026-08-30T12:00:00.000Z",
  arcticfox: "2026-08-22T16:00:00.000Z",
};

function publicScoreCurve(handle: string, score: number): PricePoint[] {
  return [
    { at: profileJoinedAt, value: 0 },
    ...(profileSettlements[handle] ?? []).map(([at, value]) => ({ at, value })),
    { at: profileSettledAt[handle] ?? profileJoinedAt, value: score },
  ];
}

const profiles: Record<string, PublicProfile> = Object.fromEntries(leaderboardEntries.map((entry) => [entry.handle, {
  handle: entry.handle,
  displayName: entry.displayName,
  initials: entry.initials,
  avatarUrl: entry.avatarUrl,
  bio: entry.handle === "arcticfox" ? portfolio.bio : "Участник закрытого пилота Premarex.",
  joinedAt: profileJoinedAt,
  rank: entry.rank,
  score: entry.score,
  settledPnl: entry.score,
  volume: entry.volume,
  accuracy: entry.accuracy,
  marketsTraded: 18 - entry.rank,
  streak: entry.streak,
  favoriteCategory: "Крипто · 1 час",
  equityCurve: publicScoreCurve(entry.handle, entry.score),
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
      { id: `${id}-yes`, label: "Да", shortLabel: "Да", probability: seed.probability, priceChange: null, color: "#c9ff65" },
      { id: `${id}-no`, label: "Нет", shortLabel: "Нет", probability: 100 - seed.probability, priceChange: null, color: "#ff7b72" },
    ],
    volume: seed.volume,
    volume24h: mockVolume24h(isoAt(firstWindowStartMs), seed.volume),
    priceChangeSince: priceChangeSinceAt(isoAt(firstWindowStartMs)),
    traders: seed.traders,
    liquidity: 920,
    sparkline: [],
    economicRelease: facts,
    reference: { provider: "forexfactory", symbol: "mock-cpiyy", interval: "release" },
  };
});

const economicDetails: Record<string, MarketDetail> = Object.fromEntries(economicSummaries.map((market) => {
  const facts = market.economicRelease!;
  const yes = market.outcomes[0];
  const no = market.outcomes[1];
  const detail: MarketDetail = {
    ...market,
    tradingFees: { profileId: "df66000d-7404-4b4f-a000-000000000001", revision: 0, takerFeeRate: 0.04, makerFeeRate: 0, feeModel: "ProbabilityWeighted", tradingFeeRate: null },
    tradingMode: "ClassicMm", minimumOrderAtoms: 100, maximumOrderAtoms: 250_000, priceTickAtoms: 1,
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

// Two natural occurrences mirror what the automation publishes: one earthquake country-month and one city-day, each
// owning exactly the two independent markets of its family, so mock mode exercises the same public model.
const dayMs = 24 * hourMs;
const monthStart = new Date(firstWindowStartMs);
monthStart.setUTCDate(1);
monthStart.setUTCHours(0, 0, 0, 0);
const monthStartMs = monthStart.getTime();
const nextMonth = new Date(monthStartMs);
nextMonth.setUTCMonth(nextMonth.getUTCMonth() + 1);
const monthEndMs = nextMonth.getTime();

const earthquakeEventId = "e-natural-jp-quakes";
const earthquakeFactsBase = {
  countryCode: "JP",
  countryNameEn: "Japan",
  countryNameRu: "Япония",
  countryLocativeRu: "в Японии",
  periodStart: isoAt(monthStartMs),
  periodEnd: isoAt(monthEndMs),
  minimumMagnitude: 3,
  thresholdSource: "History" as const,
  historyMonths: 24,
  geoVersion: "natural-earth-10m-v1",
  observedCount: null,
  result: null,
} satisfies Omit<
  NaturalEarthquakeFacts,
  "kind" | "threshold" | "rawProbabilityBps" | "baseProbabilityBps" | "conditionMetAt" | "observedMaximumMagnitude"
>;

const earthquakeSeed = [
  {
    kind: "MaximumMagnitude" as const,
    slug: "natural-eq-jp-magnitude",
    threshold: 7,
    probability: 42,
    rawProbabilityBps: 4_167,
    // The strongest event of the month already cleared the threshold: the Yes answer is determined, the payout is not.
    conditionMetAt: isoAt(Math.max(monthStartMs, generatedAtMs - 6 * hourMs)),
    observedMaximumMagnitude: 7.4,
    volume: 3_260,
    traders: 214,
  },
  {
    kind: "EarthquakeCount" as const,
    slug: "natural-eq-jp-count",
    threshold: 12,
    probability: 63,
    rawProbabilityBps: 6_250,
    conditionMetAt: null,
    observedMaximumMagnitude: null,
    volume: 1_940,
    traders: 168,
  },
];

const earthquakeSummaries: MarketSummary[] = earthquakeSeed.map((seed) => {
  const facts: NaturalEarthquakeFacts = {
    ...earthquakeFactsBase,
    kind: seed.kind,
    threshold: seed.threshold,
    rawProbabilityBps: seed.rawProbabilityBps,
    baseProbabilityBps: seed.rawProbabilityBps,
    conditionMetAt: seed.conditionMetAt,
    observedMaximumMagnitude: seed.observedMaximumMagnitude,
  };
  const id = `m-${seed.slug}`;
  const opensAt = isoAt(monthStartMs);
  const closesAt = isoAt(monthEndMs);
  return {
    id,
    slug: seed.slug,
    eventId: earthquakeEventId,
    eyebrow: ["Природа", naturalEarthquakeEyebrow(facts, "ru")].join(" · "),
    title: naturalEarthquakeTitle(facts, "ru"),
    category: "natural",
    kind: "natural_earthquake",
    status: "open",
    opensAt,
    closesAt,
    tradingClosesAt: null,
    acceptsOrders: marketAcceptsOrders("open", opensAt, closesAt, null, generatedAtMs),
    outcomes: [
      { id: `${id}-yes`, label: "Да", shortLabel: "Да", probability: seed.probability, priceChange: null, color: "#c9ff65" },
      { id: `${id}-no`, label: "Нет", shortLabel: "Нет", probability: 100 - seed.probability, priceChange: null, color: "#ff7b72" },
    ],
    volume: seed.volume,
    volume24h: mockVolume24h(opensAt, seed.volume),
    priceChangeSince: priceChangeSinceAt(opensAt),
    traders: seed.traders,
    liquidity: 1_120,
    sparkline: [],
    naturalEarthquake: facts,
    reference: { provider: "usgs", symbol: "JP", interval: "1mo" },
  };
});

// The temperature occurrence is two days old, so both of its markets are already settled from confirmed readings.
const weatherTargetDate = new Date(generatedAtMs - 2 * dayMs).toISOString().slice(0, 10);
const weatherDayStartMs = Date.parse(`${weatherTargetDate}T00:00:00+09:00`);
const weatherDayEndMs = weatherDayStartMs + dayMs;
const weatherTradingClosesMs = weatherDayStartMs - 5 * 60 * 1_000;
const weatherResolvedMs = weatherDayEndMs + 6 * hourMs;
const weatherEventId = "e-natural-tokyo-temperature";
const weatherFactsBase = {
  cityCode: "tokyo",
  cityNameEn: "Tokyo",
  cityNameRu: "Токио",
  cityLocativeRu: "в Токио",
  countryCode: "JP",
  countryNameEn: "Japan",
  countryNameRu: "Япония",
  targetDate: weatherTargetDate,
  timeZoneId: "Asia/Tokyo",
  localDayStart: isoAt(weatherDayStartMs),
  localDayEnd: isoAt(weatherDayEndMs),
  probabilitySource: "Ensemble" as const,
  fallbackReason: "None" as const,
  fallbackDetail: null,
  ensembleMembers: 31,
  ensembleModel: "gfs_seamless",
} satisfies Omit<
  NaturalWeatherFacts,
  "kind" | "thresholdCelsius" | "forecastCelsius" | "rawProbabilityBps" | "baseProbabilityBps" | "actualCelsius" | "result"
>;

const weatherSeed = [
  {
    kind: "MaximumTemperature" as const,
    slug: "natural-temp-tokyo-max",
    thresholdCelsius: 34,
    forecastCelsius: 33.6,
    probability: 58,
    rawProbabilityBps: 5_806,
    actualCelsius: 34.2,
    result: true,
    volume: 2_480,
    traders: 191,
  },
  {
    kind: "MinimumTemperature" as const,
    slug: "natural-temp-tokyo-min",
    thresholdCelsius: 25,
    forecastCelsius: 25.4,
    probability: 37,
    // The observed minimum stayed above the threshold, so No won this market of the same occurrence.
    rawProbabilityBps: 3_710,
    actualCelsius: 25.8,
    result: false,
    volume: 1_310,
    traders: 142,
  },
];

const weatherSummaries: MarketSummary[] = weatherSeed.map((seed) => {
  const facts: NaturalWeatherFacts = {
    ...weatherFactsBase,
    kind: seed.kind,
    thresholdCelsius: seed.thresholdCelsius,
    forecastCelsius: seed.forecastCelsius,
    rawProbabilityBps: seed.rawProbabilityBps,
    baseProbabilityBps: seed.rawProbabilityBps,
    actualCelsius: seed.actualCelsius,
    result: seed.result,
  };
  const id = `m-${seed.slug}`;
  const opensAt = isoAt(weatherDayStartMs - 18 * hourMs);
  const closesAt = isoAt(weatherDayEndMs);
  const tradingClosesAt = isoAt(weatherTradingClosesMs);
  return {
    id,
    slug: seed.slug,
    eventId: weatherEventId,
    eyebrow: ["Природа", naturalWeatherEyebrow(facts, "ru")].join(" · "),
    title: naturalWeatherTitle(facts, "ru"),
    category: "natural",
    kind: "natural_weather",
    status: "settled",
    opensAt,
    closesAt,
    tradingClosesAt,
    acceptsOrders: marketAcceptsOrders("settled", opensAt, closesAt, tradingClosesAt, generatedAtMs),
    outcomes: [
      { id: `${id}-yes`, label: "Да", shortLabel: "Да", probability: seed.probability, priceChange: null, color: "#c9ff65" },
      { id: `${id}-no`, label: "Нет", shortLabel: "Нет", probability: 100 - seed.probability, priceChange: null, color: "#ff7b72" },
    ],
    volume: seed.volume,
    volume24h: mockVolume24h(opensAt, seed.volume),
    priceChangeSince: priceChangeSinceAt(opensAt),
    traders: seed.traders,
    liquidity: 0,
    sparkline: [],
    naturalWeather: facts,
    reference: { provider: "open-meteo", symbol: "tokyo", interval: "1d" },
  };
});

const naturalSummaries: MarketSummary[] = [...earthquakeSummaries, ...weatherSummaries];

const naturalDetails: Record<string, MarketDetail> = Object.fromEntries(naturalSummaries.map((market) => {
  const yes = market.outcomes[0];
  const no = market.outcomes[1];
  const earthquake = market.naturalEarthquake ?? null;
  const weather = market.naturalWeather ?? null;
  const resolvedAt = earthquake ? isoAt(monthEndMs + 12 * hourMs) : isoAt(weatherResolvedMs);
  const winner = weather ? (weather.result ? yes : no) : null;
  const detail: MarketDetail = {
    ...market,
    tradingFees: { profileId: "df66000d-7404-4b4f-a000-000000000001", revision: 0, takerFeeRate: 0.04, makerFeeRate: 0, feeModel: "ProbabilityWeighted", tradingFeeRate: null },
    tradingMode: "ClassicMm", minimumOrderAtoms: 100, maximumOrderAtoms: 250_000, priceTickAtoms: 1,
    eventTitle: earthquake
      ? naturalEarthquakeEventTitle(earthquake, "ru")
      : naturalWeatherEventTitle(weather!, "ru"),
    description: earthquake
      ? naturalEarthquakeDescription(earthquake, "ru")
      : naturalWeatherDescription(weather!, "ru"),
    rules: earthquake
      ? naturalEarthquakeRules(earthquake, { closesAt: market.closesAt, expectedResolutionAt: resolvedAt }, "ru")
      : naturalWeatherRules(weather!, {
        tradingClosesAt: market.tradingClosesAt ?? null,
        closesAt: market.closesAt,
        expectedResolutionAt: resolvedAt,
      }, "ru"),
    sourceLabel: earthquake ? "USGS · earthquake catalog · M3.0+" : "Open-Meteo · gfs_seamless · daily",
    sourceUrlLabel: earthquake
      ? "Два совпадающих подтверждения каталога USGS"
      : "Два совпадающих подтверждения Open-Meteo",
    reference: earthquake
      ? { provider: "usgs", symbol: "JP", interval: "1mo" }
      : { provider: "open-meteo", symbol: "tokyo", interval: "1d" },
    observationStartsAt: earthquake ? earthquake.periodStart : weather!.localDayStart,
    observationEndsAt: earthquake ? earthquake.periodEnd : weather!.localDayEnd,
    challengeWindowMinutes: 5,
    resolvedAt,
    resolution: winner ? {
      id: `res-${market.id}`,
      revisionNumber: 1,
      correctionKind: null,
      method: "MockOpenMeteoTemperature",
      status: "Confirmed",
      winningOutcomeId: winner.id,
      payouts: market.outcomes.map((outcome) => ({ outcomeId: outcome.id, payout: outcome.id === winner.id ? 1 : 0 })),
      evidence: {
        provider: "open-meteo",
        unit: "celsius",
        thresholdCelsius: weather!.thresholdCelsius,
        actualCelsius: weather!.actualCelsius,
      },
      sourceUrl: null,
      proposedAt: resolvedAt,
      confirmedAt: resolvedAt,
      disputeStatus: null,
      compensation: 0,
      compensatedAt: null,
    } : null,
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

for (const [slug, detail] of Object.entries(naturalDetails)) marketDetails[slug] = detail;

// Two football fixtures mirror the automation: one Bundesliga and one UCL event, each with Home/Draw/Away.
const footballKickoffMs = firstWindowStartMs + 48 * hourMs;
const footballTradingClosesMs = footballKickoffMs - 5 * 60 * 1_000;
const footballResolvedMs = footballKickoffMs + 2 * hourMs;
const footballStatus = generatedAtMs < footballTradingClosesMs ? "open" as const : "closed" as const;

const footballFixtureSeed = [
  {
    eventId: "e-fb-mock-bundesliga",
    externalEventId: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
    sportKey: "soccer_germany_bundesliga",
    leagueTitleEn: "Bundesliga",
    leagueTitleRu: "Бундеслига",
    homeTeam: "Bayern Munich",
    awayTeam: "Borussia Dortmund",
    variants: [
      { variant: "Home" as const, probability: 52, volume: 2_140, traders: 186 },
      { variant: "Draw" as const, probability: 24, volume: 980, traders: 94 },
      { variant: "Away" as const, probability: 24, volume: 720, traders: 81 },
    ],
  },
  {
    eventId: "e-fb-mock-ucl",
    externalEventId: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa02",
    sportKey: "soccer_uefa_champs_league",
    leagueTitleEn: "UEFA Champions League",
    leagueTitleRu: "Лига чемпионов УЕФА",
    homeTeam: "Real Madrid",
    awayTeam: "Bayern Munich",
    variants: [
      { variant: "Home" as const, probability: 48, volume: 1_860, traders: 154 },
      { variant: "Draw" as const, probability: 26, volume: 1_040, traders: 102 },
      { variant: "Away" as const, probability: 26, volume: 690, traders: 77 },
    ],
  },
];

const footballSummaries: MarketSummary[] = footballFixtureSeed.flatMap((fixture) =>
  fixture.variants.map((seed) => {
    const facts: FootballMatchFacts = {
      variant: seed.variant,
      sportKey: fixture.sportKey,
      leagueTitleEn: fixture.leagueTitleEn,
      leagueTitleRu: fixture.leagueTitleRu,
      homeTeam: fixture.homeTeam,
      awayTeam: fixture.awayTeam,
      commenceTime: isoAt(footballKickoffMs),
      externalEventId: fixture.externalEventId,
      probabilitySource: "ConsensusOdds",
      homeScore: null,
      awayScore: null,
      result: null,
    };
    const id = `m-fb-${fixture.externalEventId.slice(-2)}-${seed.variant.toLowerCase()}`;
    const opensAt = isoAt(firstWindowStartMs);
    const closesAt = isoAt(footballKickoffMs);
    const tradingClosesAt = isoAt(footballTradingClosesMs);
    return {
      id,
      slug: `fb-mock-${fixture.externalEventId}-${seed.variant.toLowerCase()}`,
      eventId: fixture.eventId,
      eyebrow: ["Спорт", footballEyebrow(facts, "ru")].join(" · "),
      title: footballTitle(facts, "ru"),
      category: "sports",
      kind: "football_match" as const,
      status: footballStatus,
      opensAt,
      closesAt,
      tradingClosesAt,
      acceptsOrders: marketAcceptsOrders(footballStatus, opensAt, closesAt, tradingClosesAt, generatedAtMs),
      outcomes: [
        { id: `${id}-yes`, label: "Да", shortLabel: "Да", probability: seed.probability, priceChange: null, color: "#c9ff65" },
        { id: `${id}-no`, label: "Нет", shortLabel: "Нет", probability: 100 - seed.probability, priceChange: null, color: "#ff7b72" },
      ],
      volume: seed.volume,
      volume24h: mockVolume24h(opensAt, seed.volume),
      priceChangeSince: priceChangeSinceAt(opensAt),
      traders: seed.traders,
      liquidity: 1_040,
      sparkline: [],
      footballMatch: facts,
      reference: { provider: "oddsapi", symbol: facts.externalEventId, interval: "match" },
    };
  }));

const footballDetails: Record<string, MarketDetail> = Object.fromEntries(footballSummaries.map((market) => {
  const facts = market.footballMatch!;
  const yes = market.outcomes[0];
  const no = market.outcomes[1];
  const resolvedAt = isoAt(footballResolvedMs);
  const detail: MarketDetail = {
    ...market,
    tradingFees: { profileId: "df66000d-7404-4b4f-a000-000000000001", revision: 0, takerFeeRate: 0.04, makerFeeRate: 0, feeModel: "ProbabilityWeighted", tradingFeeRate: null },
    tradingMode: "ClassicMm", minimumOrderAtoms: 100, maximumOrderAtoms: 250_000, priceTickAtoms: 1,
    eventTitle: footballEventTitle(facts, "ru"),
    description: footballDescription(facts, "ru"),
    rules: footballRules(facts, market.tradingClosesAt, resolvedAt, "ru"),
    sourceLabel: "The Odds API · h2h · soccer",
    sourceUrlLabel: "Два совпадающих чтения счёта The Odds API",
    reference: { provider: "oddsapi", symbol: facts.externalEventId, interval: "match" },
    observationStartsAt: facts.commenceTime,
    observationEndsAt: resolvedAt,
    challengeWindowMinutes: 5,
    resolvedAt,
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

for (const [slug, detail] of Object.entries(footballDetails)) marketDetails[slug] = detail;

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
  {
    id: earthquakeEventId,
    title: naturalEarthquakeEventTitle(earthquakeSummaries[0].naturalEarthquake!, "ru"),
    grouping: "independent" as const,
    seriesKey: `natural-earthquake:JP:${earthquakeFactsBase.periodStart.slice(0, 7)}`,
    marketCount: earthquakeSummaries.length,
  },
  {
    id: weatherEventId,
    title: naturalWeatherEventTitle(weatherSummaries[0].naturalWeather!, "ru"),
    grouping: "independent" as const,
    seriesKey: `natural-weather:tokyo:${weatherTargetDate}`,
    marketCount: weatherSummaries.length,
  },
  ...footballFixtureSeed.map((fixture) => ({
    id: fixture.eventId,
    title: footballEventTitle({
      variant: "Home",
      sportKey: fixture.sportKey,
      leagueTitleEn: fixture.leagueTitleEn,
      leagueTitleRu: fixture.leagueTitleRu,
      homeTeam: fixture.homeTeam,
      awayTeam: fixture.awayTeam,
      commenceTime: isoAt(footballKickoffMs),
      externalEventId: fixture.externalEventId,
      probabilitySource: "ConsensusOdds" as const,
      homeScore: null,
      awayScore: null,
      result: null,
    }, "ru"),
    grouping: "mutually_exclusive" as const,
    seriesKey: `football:mock:${fixture.sportKey}`,
    marketCount: fixture.variants.length,
  })),
];

const allMockMarkets = [...marketSummaries, ...economicSummaries, ...naturalSummaries, ...footballSummaries].map((market) => {
  const detail = marketDetails[market.slug];
  const outcomes = market.outcomes.map((outcome) => {
    const ask = executableBookForOutcome(detail, outcome.id).asks[0]?.price;
    return { ...outcome, bestAskAtoms: ask === undefined ? null : Math.round(ask * 10_000) };
  });
  marketDetails[market.slug] = { ...detail, outcomes };
  return { ...market, outcomes };
});

export const homeSnapshot: HomeSnapshot = {
  categories,
  markets: allMockMarkets,
  events: discoveryEvents,
  platformStats: { volume24h: sumVolume24h(allMockMarkets), openMarkets: 13, tradersOnline: 84 },
  pulse: marketSummaries.slice(0, 2).map((market) => ({
    id: market.id,
    label: market.eyebrow.replace(" · Binance Spot", ""),
    value: market.outcomes[0].probability,
    change: market.outcomes[0].priceChange,
    changePeriod: priceChangePeriod(market.priceChangeSince, market.opensAt),
    slug: market.slug,
  })),
  leaderboard: leaderboardEntries,
};

/**
 * Two brands so a mock run exercises both a served tenant and an unpublished draft, and both theme modes. The
 * palettes come from the same derivation the constructor uses, so the mock brand page cannot drift from the live one.
 */
export const whiteLabelPreviews: WhiteLabelPreview[] = [
  {
    id: "8f14e45f-ceea-467a-9b3e-1f6e4c2a0001",
    slug: "solaris",
    name: "Solaris Markets",
    status: "Active",
    defaultLocale: "ru",
    logoUrl: null,
    logoDarkUrl: null,
    faviconUrl: null,
    supportEmail: "support@solaris.example",
    colorSchemes: [
      {
        mode: "Dark",
        name: "Solaris dark",
        palette: paletteFromConstructor({
          ...defaultConstructorColors,
          background: "#0a0d14",
          surface: "#121826",
          accent: "#7cc4ff",
          accentContrast: "#04121f",
          border: "#26314a",
        }),
        extraTokens: null,
      },
    ],
  },
  {
    id: "8f14e45f-ceea-467a-9b3e-1f6e4c2a0002",
    slug: "verdant",
    name: "Verdant",
    status: "Draft",
    defaultLocale: "en",
    logoUrl: null,
    logoDarkUrl: null,
    faviconUrl: null,
    supportEmail: null,
    colorSchemes: [
      {
        mode: "Light",
        name: "Verdant light",
        palette: paletteFromConstructor({
          ...lightConstructorColors,
          accent: "#1f7a3d",
          accentContrast: "#ffffff",
        }),
        extraTokens: null,
      },
    ],
  },
];

export { marketDetails, portfolio, profiles };
