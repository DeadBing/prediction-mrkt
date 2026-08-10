import type {
  Category,
  HomeSnapshot,
  LeaderboardEntry,
  MarketDetail,
  MarketSummary,
  PortfolioSnapshot,
  PublicProfile,
  Season,
} from "./types";

const categories: Category[] = [
  { id: "all", slug: "all", label: "Все рынки", count: 24 },
  { id: "crypto", slug: "crypto", label: "Крипто", count: 8 },
  { id: "tech", slug: "tech", label: "Технологии", count: 6 },
  { id: "economy", slug: "economy", label: "Экономика", count: 4 },
  { id: "sports", slug: "sports", label: "Спорт", count: 3 },
  { id: "culture", slug: "culture", label: "Культура", count: 3 },
];

const marketSummaries: MarketSummary[] = [
  {
    id: "m-ai-model",
    slug: "ai-model-leader-2026",
    eyebrow: "Технологии · выбор года",
    title: "Чья AI-модель возглавит публичный рейтинг к концу 2026 года?",
    category: "tech",
    kind: "manual",
    status: "open",
    closesAt: "2026-12-20T18:00:00.000Z",
    featured: true,
    outcomes: [
      { id: "o-openai", label: "OpenAI", shortLabel: "OpenAI", probability: 42, change24h: 3.2, color: "#c9ff65" },
      { id: "o-google", label: "Google DeepMind", shortLabel: "Google", probability: 31, change24h: -1.4, color: "#6ee7ff" },
      { id: "o-anthropic", label: "Anthropic", shortLabel: "Anthropic", probability: 19, change24h: -0.8, color: "#ffb86b" },
      { id: "o-other", label: "Другая лаборатория", shortLabel: "Другая", probability: 8, change24h: -1, color: "#a78bfa" },
    ],
    volume: 2_842_300,
    traders: 1847,
    liquidity: 428_000,
    sparkline: [28, 31, 30, 34, 33, 36, 35, 39, 37, 40, 42],
  },
  {
    id: "m-btc-hour",
    slug: "btc-up-aug-10-20",
    eyebrow: "Крипто · авто-маркет",
    title: "BTC будет выше в 21:00 МСК, чем в 20:00?",
    category: "crypto",
    kind: "price_direction",
    status: "closing",
    closesAt: "2026-08-10T18:59:30.000Z",
    outcomes: [
      { id: "o-btc-up", label: "Выше", shortLabel: "Выше", probability: 57, change24h: 4.1, color: "#c9ff65" },
      { id: "o-btc-down", label: "Ниже", shortLabel: "Ниже", probability: 43, change24h: -4.1, color: "#ff6b6b" },
    ],
    volume: 684_900,
    traders: 512,
    liquidity: 184_300,
    sparkline: [49, 52, 51, 50, 54, 53, 56, 55, 58, 57],
  },
  {
    id: "m-rate",
    slug: "key-rate-under-15-december",
    eyebrow: "Экономика · Россия",
    title: "Ключевая ставка будет ниже 15% к 20 декабря 2026 года?",
    category: "economy",
    kind: "manual",
    status: "open",
    closesAt: "2026-12-18T08:00:00.000Z",
    outcomes: [
      { id: "o-rate-yes", label: "Да, ниже 15%", shortLabel: "Да", probability: 64, change24h: 1.6, color: "#c9ff65" },
      { id: "o-rate-no", label: "Нет, 15% или выше", shortLabel: "Нет", probability: 36, change24h: -1.6, color: "#ffb86b" },
    ],
    volume: 1_273_800,
    traders: 936,
    liquidity: 292_700,
    sparkline: [55, 54, 58, 57, 59, 61, 60, 62, 64],
  },
  {
    id: "m-football",
    slug: "rpl-champion-2027",
    eyebrow: "Спорт · футбол",
    title: "Кто станет чемпионом России по футболу в сезоне 2026/27?",
    category: "sports",
    kind: "manual",
    status: "open",
    closesAt: "2027-05-20T16:00:00.000Z",
    outcomes: [
      { id: "o-zenit", label: "Зенит", shortLabel: "Зенит", probability: 38, change24h: -2.2, color: "#6ee7ff" },
      { id: "o-krasnodar", label: "Краснодар", shortLabel: "Краснодар", probability: 29, change24h: 2.8, color: "#c9ff65" },
      { id: "o-cska", label: "ЦСКА", shortLabel: "ЦСКА", probability: 18, change24h: 0.3, color: "#ff6b6b" },
      { id: "o-football-other", label: "Другой клуб", shortLabel: "Другой", probability: 15, change24h: -0.9, color: "#a78bfa" },
    ],
    volume: 946_200,
    traders: 1104,
    liquidity: 198_400,
    sparkline: [42, 41, 43, 40, 39, 41, 40, 38],
  },
  {
    id: "m-eth",
    slug: "eth-over-5000-october",
    eyebrow: "Крипто · цена",
    title: "Ethereum коснётся отметки $5 000 до 1 октября 2026 года?",
    category: "crypto",
    kind: "manual",
    status: "open",
    closesAt: "2026-09-30T20:59:30.000Z",
    outcomes: [
      { id: "o-eth-yes", label: "Да", shortLabel: "Да", probability: 27, change24h: 5.4, color: "#c9ff65" },
      { id: "o-eth-no", label: "Нет", shortLabel: "Нет", probability: 73, change24h: -5.4, color: "#ff6b6b" },
    ],
    volume: 2_104_500,
    traders: 1538,
    liquidity: 376_800,
    sparkline: [18, 20, 19, 21, 22, 20, 23, 25, 24, 27],
  },
  {
    id: "m-space",
    slug: "next-lunar-landing",
    eyebrow: "Наука · космос",
    title: "Кто следующим совершит мягкую посадку на Луну?",
    category: "tech",
    kind: "manual",
    status: "open",
    closesAt: "2027-03-01T09:00:00.000Z",
    outcomes: [
      { id: "o-nasa", label: "NASA / партнёры", shortLabel: "NASA", probability: 34, change24h: 0.8, color: "#6ee7ff" },
      { id: "o-china", label: "Китай", shortLabel: "Китай", probability: 41, change24h: 1.2, color: "#c9ff65" },
      { id: "o-india", label: "Индия", shortLabel: "Индия", probability: 16, change24h: -0.7, color: "#ffb86b" },
      { id: "o-other-space", label: "Другая страна", shortLabel: "Другая", probability: 9, change24h: -1.3, color: "#a78bfa" },
    ],
    volume: 718_600,
    traders: 683,
    liquidity: 165_200,
    sparkline: [35, 37, 36, 38, 40, 39, 42, 41],
  },
];

const aiPriceHistory = [
  ["2026-07-11T12:00:00Z", 24],
  ["2026-07-14T12:00:00Z", 27],
  ["2026-07-17T12:00:00Z", 25],
  ["2026-07-20T12:00:00Z", 31],
  ["2026-07-23T12:00:00Z", 29],
  ["2026-07-26T12:00:00Z", 34],
  ["2026-07-29T12:00:00Z", 33],
  ["2026-08-01T12:00:00Z", 38],
  ["2026-08-04T12:00:00Z", 36],
  ["2026-08-07T12:00:00Z", 39],
  ["2026-08-10T12:00:00Z", 42],
] as const;

const createBook = (center: number) => ({
  bids: [1, 2, 3, 4, 5].map((delta, index) => ({
    price: center - delta,
    quantity: [680, 1120, 840, 1950, 730][index],
    total: [680, 1800, 2640, 4590, 5320][index],
  })),
  asks: [1, 2, 3, 4, 5].map((delta, index) => ({
    price: center + delta,
    quantity: [740, 980, 1360, 610, 1840][index],
    total: [740, 1720, 3080, 3690, 5530][index],
  })),
});

const marketDetails: Record<string, MarketDetail> = Object.fromEntries(
  marketSummaries.map((market) => {
    const isAi = market.slug === "ai-model-leader-2026";
    const detail: MarketDetail = {
      ...market,
      eventTitle: isAi ? "Большая AI-гонка · 2026" : market.eyebrow,
      description: isAi
        ? "Рынок оценивает, чья флагманская модель займёт первое место в публичном агрегированном рейтинге на дату закрытия. Каждый исход торгуется отдельно."
        : "Вероятность события формируется участниками в открытой книге заявок. Цена контракта показывает текущую оценку рынка.",
      rules: isAi
        ? [
            "Победитель определяется по среднему месту в LMSYS Arena и Artificial Analysis.",
            "Учитываются публично доступные модели общего назначения.",
            "Если два участника делят первое место, решающим становится рейтинг LMSYS Arena.",
          ]
        : [
            "В расчёт принимается только указанный источник данных.",
            "Экономические условия не меняются после открытия торгов.",
            "При недоступности источника маркет переводится на ручную проверку.",
          ],
      sourceLabel: isAi ? "LMSYS Arena + Artificial Analysis" : market.kind === "price_direction" ? "Coinbase Exchange · 1h candle" : "Официальный источник события",
      sourceUrlLabel: "Методика разрешения",
      resolvedAt: market.closesAt,
      priceHistory: Object.fromEntries(
        market.outcomes.map((outcome, outcomeIndex) => [
          outcome.id,
          aiPriceHistory.map(([at, value], index) => ({
            at,
            value: isAi && outcomeIndex === 0
              ? value
              : Math.max(3, Math.round(outcome.probability + Math.sin(index * 1.17 + outcomeIndex) * 4 - 2)),
          })),
        ]),
      ),
      orderBooks: Object.fromEntries(
        market.outcomes.map((outcome) => [outcome.id, createBook(outcome.probability)]),
      ),
      recentTrades: [
        { id: "t1", side: "buy", price: market.outcomes[0].probability, quantity: 80, at: "2026-08-10T15:42:10Z" },
        { id: "t2", side: "sell", price: market.outcomes[0].probability - 1, quantity: 125, at: "2026-08-10T15:41:38Z" },
        { id: "t3", side: "buy", price: market.outcomes[0].probability, quantity: 40, at: "2026-08-10T15:40:12Z" },
        { id: "t4", side: "buy", price: market.outcomes[0].probability - 1, quantity: 210, at: "2026-08-10T15:38:54Z" },
        { id: "t5", side: "sell", price: market.outcomes[0].probability - 2, quantity: 65, at: "2026-08-10T15:37:19Z" },
      ],
    };
    return [market.slug, detail];
  }),
);

export const leaderboardEntries: LeaderboardEntry[] = [
  { rank: 1, handle: "northstar", displayName: "Полярная звезда", initials: "ПЗ", score: 48_720, volume: 824_900, accuracy: 71, streak: 9 },
  { rank: 2, handle: "quietalpha", displayName: "Quiet Alpha", initials: "QA", score: 41_360, volume: 693_400, accuracy: 68, streak: 7 },
  { rank: 3, handle: "nevsky", displayName: "Невский", initials: "НВ", score: 36_940, volume: 711_800, accuracy: 65, streak: 6 },
  { rank: 4, handle: "sonya-data", displayName: "Соня Данные", initials: "СД", score: 31_220, volume: 502_300, accuracy: 64, streak: 4 },
  { rank: 5, handle: "arcticfox", displayName: "Алексей Лисов", initials: "АЛ", score: 27_580, volume: 468_900, accuracy: 62, streak: 5, isCurrentUser: true },
  { rank: 6, handle: "volga-trader", displayName: "Volga Trader", initials: "VT", score: 24_810, volume: 419_600, accuracy: 61, streak: 3 },
  { rank: 7, handle: "signal-noise", displayName: "Сигнал / Шум", initials: "СШ", score: 21_470, volume: 544_200, accuracy: 58, streak: 4 },
  { rank: 8, handle: "mira", displayName: "Мира", initials: "МИ", score: 18_920, volume: 307_500, accuracy: 60, streak: 2 },
  { rank: 9, handle: "bayesclub", displayName: "Клуб Байеса", initials: "КБ", score: 17_680, volume: 391_700, accuracy: 57, streak: 2 },
  { rank: 10, handle: "late-entry", displayName: "Поздний вход", initials: "ПВ", score: 15_340, volume: 284_100, accuracy: 56, streak: 3 },
];

export const activeSeason: Season = {
  id: "season-summer-26",
  label: "Сезон · Лето 2026",
  startsAt: "2026-06-01T00:00:00Z",
  endsAt: "2026-08-31T20:59:59Z",
  status: "active",
  prizeLabel: "Репутация и значок основателя",
};

const portfolio: PortfolioSnapshot = {
  handle: "arcticfox",
  displayName: "Алексей Лисов",
  avatarUrl: null,
  bio: "Слежу за технологиями и макроэкономикой. Стараюсь менять мнение быстрее, чем меняются данные.",
  isPublic: true,
  availableBalance: 91_420,
  reservedBalance: 8_600,
  portfolioValue: 128_450,
  positionsPnl: 27_580,
  pnlChange30d: 12.4,
  equityCurve: aiPriceHistory.map(([at], index) => ({ at, value: 100_000 + [0, 2800, 1200, 6900, 8400, 11_300, 13_200, 18_100, 21_400, 24_700, 28_450][index] })),
  positions: [
    { id: "p1", marketId: "m-ai-model", marketSlug: "ai-model-leader-2026", marketTitle: "Лидер AI-рейтинга к концу 2026", outcome: "OpenAI", probability: 42, quantity: 460, averagePrice: 34, currentValue: 19_320, pnl: 3680, closesAt: "2026-12-20T18:00:00Z", color: "#c9ff65" },
    { id: "p2", marketId: "m-rate", marketSlug: "key-rate-under-15-december", marketTitle: "Ставка ниже 15% к 20 декабря", outcome: "Да", probability: 64, quantity: 280, averagePrice: 57, currentValue: 17_920, pnl: 1960, closesAt: "2026-12-18T08:00:00Z", color: "#6ee7ff" },
    { id: "p3", marketId: "m-football", marketSlug: "rpl-champion-2027", marketTitle: "Чемпион России 2026/27", outcome: "Краснодар", probability: 29, quantity: 350, averagePrice: 31, currentValue: 10_150, pnl: -700, closesAt: "2027-05-20T16:00:00Z", color: "#ffb86b" },
  ],
  orders: [
    { id: "ord-1", marketId: "m-eth", marketSlug: "eth-over-5000-october", marketTitle: "ETH достигнет $5 000 до октября", outcome: "Да", side: "buy", price: 24, filled: 120, quantity: 300, createdAt: "2026-08-10T14:18:00Z" },
    { id: "ord-2", marketId: "m-ai-model", marketSlug: "ai-model-leader-2026", marketTitle: "Лидер AI-рейтинга к концу 2026", outcome: "OpenAI", side: "sell", price: 47, filled: 0, quantity: 150, createdAt: "2026-08-10T12:36:00Z" },
  ],
};

const profiles: Record<string, PublicProfile> = {
  arcticfox: {
    handle: "arcticfox",
    displayName: "Алексей Лисов",
    initials: "АЛ",
    bio: "Слежу за технологиями и макроэкономикой. Стараюсь менять мнение быстрее, чем меняются данные.",
    joinedAt: "2026-05-14T00:00:00Z",
    rank: 5,
    score: 31_420,
    settledPnl: 27_580,
    volume: 468_900,
    accuracy: 62,
    marketsTraded: 84,
    streak: 5,
    favoriteCategory: "Технологии",
    equityCurve: portfolio.equityCurve,
    recentCalls: [
      { id: "c1", title: "BTC выше $118 000 к 1 августа", outcome: "Нет", result: "won", pnl: 4200, resolvedAt: "2026-08-01T00:00:00Z" },
      { id: "c2", title: "Apple представит складной iPhone в июне", outcome: "Нет", result: "won", pnl: 2860, resolvedAt: "2026-06-20T00:00:00Z" },
      { id: "c3", title: "ETH выше BTC по доходности за июль", outcome: "Да", result: "lost", pnl: -1840, resolvedAt: "2026-08-01T00:00:00Z" },
    ],
  },
};

for (const entry of leaderboardEntries) {
  if (profiles[entry.handle]) continue;
  profiles[entry.handle] = {
    handle: entry.handle,
    displayName: entry.displayName,
    initials: entry.initials,
    bio: "Участник открытого рынка прогнозов. Публичная статистика учитывает только завершённые маркеты.",
    joinedAt: "2026-04-18T00:00:00Z",
    rank: entry.rank,
    score: entry.score,
    settledPnl: entry.score,
    volume: entry.volume,
    accuracy: entry.accuracy,
    marketsTraded: 96 - entry.rank * 3,
    streak: entry.streak,
    favoriteCategory: entry.rank % 2 ? "Крипто" : "Экономика",
    equityCurve: portfolio.equityCurve.map((point, index) => ({ ...point, value: 100_000 + Math.round((point.value - 100_000) * (1.65 - entry.rank * 0.06)) + index * 170 })),
    recentCalls: profiles.arcticfox.recentCalls,
  };
}

export const homeSnapshot: HomeSnapshot = {
  categories,
  markets: marketSummaries,
  platformStats: {
    volume24h: 8_420_000,
    openMarkets: 24,
    tradersOnline: 1284,
  },
  pulse: [
    { id: "pulse-btc", label: "BTC · следующий час", value: 57, change: 4.1, slug: "btc-up-aug-10-20" },
    { id: "pulse-ai", label: "OpenAI · лидер 2026", value: 42, change: 3.2, slug: "ai-model-leader-2026" },
    { id: "pulse-rate", label: "Ставка ниже 15%", value: 64, change: 1.6, slug: "key-rate-under-15-december" },
    { id: "pulse-eth", label: "ETH выше $5 000", value: 27, change: 5.4, slug: "eth-over-5000-october" },
  ],
  leaderboard: leaderboardEntries.slice(0, 5),
};

export { marketDetails, portfolio, profiles };
