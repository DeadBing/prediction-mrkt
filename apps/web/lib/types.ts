import type { EconomicReleaseFacts } from "./economic-release-copy";
import type { FootballMatchFacts } from "./football-copy";
import type { Locale } from "./locale";
import type { NaturalEarthquakeFacts, NaturalWeatherFacts } from "./natural-copy";
import type { PriceChangePeriod } from "./price-change";
import type { WhiteLabelMode, WhiteLabelPalette } from "./white-label";

export type MarketStatus =
  | "draft"
  | "scheduled"
  | "open"
  | "suspended"
  | "closing"
  | "closed"
  | "resolving"
  | "settling"
  | "settled"
  | "cancelled";
export type MarketKind =
  | "manual"
  | "price_direction"
  | "economic_release"
  | "natural_earthquake"
  | "natural_weather"
  | "football_match";

/** How the markets of one event relate to each other. `none` means the event is a plain container. */
export type MarketGroupingKind = "none" | "independent" | "mutually_exclusive";
export type OrderSide = "buy" | "sell";
export type OrderTimeInForce = "GTC" | "IOC" | "FOK";
export type LeaderboardPeriod = "week" | "month" | "all";

export interface Category {
  id: string;
  slug: string;
  label: string;
  count: number;
}

export interface Outcome {
  id: string;
  label: string;
  shortLabel: string;
  probability: number;
  /** Best direct or complementary BUY price, in atoms. Empty books have no offer. */
  bestAskAtoms?: number | null;
  /**
   * Traded price change in percentage points since `MarketSummary.priceChangeSince`, derived exactly from the API's
   * `priceChangeAtoms` (100 atoms = 1 point); null when the outcome has not traded in that period.
   */
  priceChange: number | null;
  color: string;
}

export interface PricePoint {
  at: string;
  value: number;
}

export type MarketHistoryRange = "1h" | "1d" | "1w" | "1mo" | "all";

export interface MarketHistoryPoint {
  at: string;
  openPriceAtoms: number;
  highPriceAtoms: number;
  lowPriceAtoms: number;
  closePriceAtoms: number;
  volumeAtoms: number;
  tradeCount: number;
  isBaseline: boolean;
}

export interface MarketOutcomeHistory {
  outcomeId: string;
  initialPriceAtoms: number;
  points: MarketHistoryPoint[];
}

export interface MarketHistorySnapshot {
  marketId: string;
  range: MarketHistoryRange;
  bucketSeconds: number;
  asOf: string;
  truncated: boolean;
  outcomes: MarketOutcomeHistory[];
}

export interface OrderBookLevel {
  /** BID quantity eligible for participant complete-set matching; missing means unavailable. */
  participantQuantity?: number;
  price: number;
  quantity: number;
  total: number;
}

export interface RecentTrade {
  id: string;
  outcomeId?: string;
  side?: OrderSide;
  price: number;
  quantity: number;
  at: string;
}

export interface MarketResolution {
  id: string;
  revisionNumber: number;
  correctionKind: string | null;
  method: string;
  status: string;
  winningOutcomeId: string | null;
  payouts: Array<{ outcomeId: string; payout: number }>;
  evidence: Record<string, unknown>;
  sourceUrl: string | null;
  proposedAt: string;
  confirmedAt: string | null;
  disputeStatus: string | null;
  compensation: number;
  compensatedAt: string | null;
}

/** The structured economic-release facts, shared with the copy module so both languages read the same data. */
export type EconomicReleaseSummary = EconomicReleaseFacts;

/**
 * The structured earthquake and temperature facts, shared with the natural copy module the same way. Probabilities
 * stay in basis points, exactly as the API reports them.
 */
export type NaturalEarthquakeSummary = NaturalEarthquakeFacts;
export type NaturalWeatherSummary = NaturalWeatherFacts;
export type FootballMatchSummary = FootballMatchFacts;

export interface DiscoveryEvent {
  id: string;
  title: string;
  grouping: MarketGroupingKind;
  seriesKey: string | null;
  marketCount: number;
}

export interface EventDetail {
  id: string;
  slug: string;
  title: string;
  description: string | null;
  grouping: MarketGroupingKind;
  seriesKey: string | null;
  markets: MarketSummary[];
}

export interface MarketSummary {
  id: string;
  slug: string;
  eventId: string;
  eyebrow: string;
  title: string;
  category: string;
  kind: MarketKind;
  status: MarketStatus;
  opensAt: string;
  closesAt: string;
  tradingClosesAt?: string | null;
  tradingEndedAt?: string | null;
  tradingAsOf?: number;
  acceptsOrders: boolean;
  outcomes: Outcome[];
  volume: number;
  traders: number;
  liquidity: number;
  /** VUSD derived from `volume24hAtoms`: fills of the last 24 hours. Null when the API predates the field. */
  volume24h: number | null;
  /** Start of the `priceChange` period: the later of `opensAt` and 24 hours before the read; null before opening. */
  priceChangeSince: string | null;
  featured?: boolean;
  sparkline: number[];
  /** Frozen period-start strike for automated price-direction markets. */
  strikePrice?: number | null;
  /** Source of the market's reference data, as exposed by the summary endpoint; null when the API omits it. */
  reference?: {
    provider: string;
    symbol: string;
    interval: string;
  } | null;
  /** Present once a payout vector exists, so cards can show 100/0 instead of the last trade. */
  resolution?: Pick<MarketResolution, "winningOutcomeId" | "payouts"> | null;
  economicRelease?: EconomicReleaseSummary | null;
  /** Only one natural family is ever present on a market, and only for the two natural templates. */
  naturalEarthquake?: NaturalEarthquakeSummary | null;
  naturalWeather?: NaturalWeatherSummary | null;
  /** Present only on the three Home/Draw/Away variants of one football fixture. */
  footballMatch?: FootballMatchSummary | null;
}

export interface MarketDetail extends MarketSummary {
  tradingFees: TradingFeeProfile | null;
  tradingMode?: "ClassicMm" | "P2POnly" | "Automatic";
  minimumOrderAtoms?: number;
  maximumOrderAtoms?: number;
  priceTickAtoms?: number;
  /** Marginal LMSR prices, not executable quotes or resting book depth. */
  smartMmQuote?: {
    yesOutcomeId: string;
    noOutcomeId: string;
    yesMarginalPriceAtoms: number;
    noMarginalPriceAtoms: number;
    updatedAt: string;
  } | null;
  eventTitle: string;
  description: string;
  rules: string[];
  sourceLabel: string;
  sourceUrlLabel: string;
  observationStartsAt: string | null;
  observationEndsAt: string | null;
  challengeWindowMinutes: number | null;
  resolvedAt: string | null;
  resolution: MarketResolution | null;
  priceHistory: Record<string, PricePoint[]>;
  orderBooks: Record<
    string,
    {
      bids: OrderBookLevel[];
      asks: OrderBookLevel[];
    }
  >;
  recentTrades: RecentTrade[];
}

export interface PlatformStats {
  volume24h: number | null;
  openMarkets: number;
  tradersOnline: number | null;
}

export interface PulseItem {
  id: string;
  label: string;
  value: number;
  change: number | null;
  changePeriod?: PriceChangePeriod | null;
  slug: string;
}

export interface Position {
  id: string;
  marketId: string;
  marketSlug: string;
  marketTitle: string;
  outcome: string;
  probability: number;
  quantity: number;
  averagePrice: number;
  currentValue: number;
  pnl: number;
  closesAt: string;
  color: string;
}

export interface OpenOrder {
  id: string;
  marketId: string;
  marketSlug: string;
  marketTitle: string;
  outcome: string;
  side: OrderSide;
  price: number;
  filled: number;
  quantity: number;
  createdAt: string;
}

export type AccountOrderStatus = "open" | "partially_filled" | "filled" | "cancelled" | "rejected" | "expired";

export interface AccountOrder extends OpenOrder {
  totalFeeAtoms: number | null;
  fillCount: number;
  fills: AccountOrderFill[];
  status: AccountOrderStatus;
  timeInForce: OrderTimeInForce;
  remaining: number;
  closedAt: string | null;
}

export interface AccountTrade {
  id: string;
  marketId: string;
  marketSlug: string;
  marketTitle: string;
  outcome: string;
  side: OrderSide;
  price: number;
  quantity: number;
  total: number;
  isMaker: boolean;
  feeAtoms: number | null;
  appliedFeeRate: number | null;
  feeProfileId: string | null;
  feeProfileRevision: number | null;
  feeModel?: "ProbabilityWeighted" | "ExecutedNotional" | null;
  createdAt: string;
}

export interface TradingFeeProfile {
  profileId: string | null;
  revision: number;
  takerFeeRate: number;
  makerFeeRate: number;
  feeModel?: "ProbabilityWeighted" | "ExecutedNotional";
  tradingFeeRate?: number | null;
}

export interface AccountOrderFill {
  id: string;
  quantity: number;
  priceAtoms: number;
  feeAtoms: number;
  appliedFeeRate: number;
  feeProfileId: string | null;
  feeProfileRevision: number;
  feeModel?: "ProbabilityWeighted" | "ExecutedNotional" | null;
  isMaker: boolean;
  createdAt: string;
}

export interface BalanceMovement {
  id: string;
  type: string;
  bucket: "available" | "reserved" | "collateral";
  amount: number;
  reference: string;
  createdAt: string;
}

export interface PortfolioSnapshot {
  handle: string;
  displayName: string;
  avatarUrl?: string | null;
  bio: string;
  isPublic: boolean;
  availableBalance: number;
  reservedBalance: number;
  portfolioValue: number;
  positionsPnl: number;
  pnlChange30d: number | null;
  positions: Position[];
  orders: OpenOrder[];
  orderHistory: AccountOrder[];
  trades: AccountTrade[];
  balanceHistory: BalanceMovement[];
  equityCurve: PricePoint[];
}

export interface Season {
  id: string;
  label: string;
  startsAt: string;
  endsAt: string | null;
  status: "active" | "finished";
  prizeLabel: string;
}

export interface LeaderboardEntry {
  rank: number;
  handle: string;
  displayName: string;
  initials: string;
  avatarUrl?: string | null;
  score: number;
  volume: number;
  settledMarkets?: number;
  accuracy: number;
  streak: number;
  isCurrentUser?: boolean;
}

export interface PublicProfile {
  handle: string;
  displayName: string;
  initials: string;
  avatarUrl?: string | null;
  bio: string;
  joinedAt: string;
  rank: number;
  score: number;
  settledPnl: number;
  volume: number;
  accuracy: number;
  marketsTraded: number;
  streak: number;
  favoriteCategory: string;
  equityCurve: PricePoint[];
  recentCalls: Array<{
    id: string;
    title: string;
    outcome: string;
    result: "won" | "lost";
    pnl: number;
    resolvedAt: string;
    marketSlug?: string;
  }>;
}

export interface HomeSnapshot {
  categories: Category[];
  markets: MarketSummary[];
  events: DiscoveryEvent[];
  platformStats: PlatformStats;
  pulse: PulseItem[];
  leaderboard: LeaderboardEntry[];
}

export type WhiteLabelStatus = "Draft" | "Active" | "Suspended";

export interface WhiteLabelColorScheme {
  mode: WhiteLabelMode;
  name: string;
  palette: WhiteLabelPalette;
  extraTokens: Record<string, string> | null;
}

/**
 * A brand addressed by its identifier. It exists for the preview page, so it deliberately carries no owner, host or
 * fallback flag — see `docs/white-label-contract.md`.
 */
export interface WhiteLabelPreview {
  id: string;
  slug: string;
  name: string;
  status: WhiteLabelStatus;
  defaultLocale: Locale;
  logoUrl: string | null;
  logoDarkUrl: string | null;
  faviconUrl: string | null;
  supportEmail: string | null;
  colorSchemes: WhiteLabelColorScheme[];
}

export interface PredictionMarketApi {
  getHome(): Promise<HomeSnapshot>;
  getWhiteLabelPreview(id: string): Promise<WhiteLabelPreview | null>;
  getEvent(eventId: string): Promise<EventDetail | null>;
  getMarket(slug: string): Promise<MarketDetail | null>;
  getMarketById(id: string): Promise<MarketDetail | null>;
  getPortfolio(): Promise<PortfolioSnapshot>;
  getLeaderboard(period?: LeaderboardPeriod): Promise<{ season: Season; entries: LeaderboardEntry[] }>;
  getPublicProfile(handle: string): Promise<PublicProfile | null>;
  getPublicProfileEquity(handle: string): Promise<PricePoint[]>;
}
