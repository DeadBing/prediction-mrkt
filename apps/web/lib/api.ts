import { safeBrandAssets } from "../../shared/asset-url";
import "server-only";

import { cookies } from "next/headers";
import { serverWhiteLabelToken } from "./server-white-label";
import { whiteLabelHeader } from "./white-label-path";
import { activeSeason, homeSnapshot, leaderboardEntries, marketDetails, portfolio, profiles, whiteLabelPreviews } from "./mock-data";
import { localeTag, parseLocale, pick, type Locale } from "./locale";
import type { WhiteLabelPalette } from "./white-label";
import { getServerLocale } from "./server-locale";
import { localizedCategoryLabel } from "./category-copy";
import { displayOutcomeTitle } from "./outcome-copy";
import {
  displaySourceSymbol,
  isTwelveDataProvider,
  localizedPriceDirectionTitle,
  priceDirectionDescription,
  priceDirectionPeriodLabel,
  priceDirectionRules,
  sourceProviderLabel,
} from "./price-direction-copy";
import { selectHomeDiscoveryMarkets, sumVolume24h } from "./home-discovery";
import { marketAcceptsOrders } from "./market-trading";
import { priceChangePeriod } from "./price-change";
import { profileEquityCurve, type ProfileEquityPoint } from "./profile-equity";
import { applyResolvedOutcomePresentation } from "./settled-display";
import {
  economicReleaseDescription,
  localizedEconomicReleaseEventDescription,
  economicReleaseEventTitle,
  economicReleaseEyebrow,
  economicReleaseRules,
  economicReleaseTitle,
} from "./economic-release-copy";
import {
  localizedFootballEventDescription,
  footballDescription,
  footballEventTitle,
  footballEyebrow,
  footballRules,
  footballTitle,
  type FootballMatchFacts,
} from "./football-copy";
import {
  localizedNaturalEventDescription,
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
import type {
  Category,
  AccountOrder,
  AccountOrderStatus,
  AccountTrade,
  BalanceMovement,
  DiscoveryEvent,
  EventDetail,
  HomeSnapshot,
  LeaderboardEntry,
  LeaderboardPeriod,
  MarketDetail,
  MarketGroupingKind,
  MarketKind,
  MarketStatus,
  MarketSummary,
  OpenOrder,
  OrderBookLevel,
  Outcome,
  PortfolioSnapshot,
  PricePoint,
  PredictionMarketApi,
  Season,
  WhiteLabelPreview,
} from "./types";

const ATOMS_PER_VUSD = 10_000;
const OUTCOME_COLORS = ["#c9ff65", "#6ee7ff", "#ffb86b", "#a78bfa", "#ff7474", "#67e8b4", "#f9a8d4", "#93c5fd", "#fde047", "#d8b4fe"];

interface BackendCategory {
  id: string;
  slug: string;
  title: string;
}

interface BackendWhiteLabelPreview {
  id: string;
  slug: string;
  name: string;
  status: string;
  defaultLocale: string;
  logoUrl: string | null;
  logoDarkUrl: string | null;
  faviconUrl: string | null;
  supportEmail: string | null;
  colorSchemes: Array<{
    mode: string;
    name: string;
    palette: WhiteLabelPalette;
    extraTokens: Record<string, string> | null;
  }>;
}

function mapWhiteLabelPreview(raw: BackendWhiteLabelPreview): WhiteLabelPreview {
  return safeBrandAssets({
    id: raw.id,
    slug: raw.slug,
    name: raw.name,
    status: raw.status === "Active" || raw.status === "Suspended" ? raw.status : "Draft",
    defaultLocale: parseLocale(raw.defaultLocale),
    logoUrl: raw.logoUrl,
    logoDarkUrl: raw.logoDarkUrl,
    faviconUrl: raw.faviconUrl,
    supportEmail: raw.supportEmail,
    colorSchemes: raw.colorSchemes.map((scheme) => ({
      mode: scheme.mode === "Light" ? "Light" : "Dark",
      name: scheme.name,
      palette: scheme.palette,
      extraTokens: scheme.extraTokens,
    })),
  });
}

interface BackendEvent {
  id: string;
  categoryId: string;
  slug: string;
  title: string;
  description: string | null;
  imageUrl: string | null;
  startsAt: string | null;
  grouping: string;
  seriesKey: string | null;
  marketCount: number;
}

interface BackendEventDetail {
  id: string;
  categoryId: string;
  slug: string;
  title: string;
  description: string | null;
  imageUrl: string | null;
  startsAt: string | null;
  grouping: string;
  seriesKey: string | null;
  markets: BackendMarket[];
}

interface BackendOutcome {
  outcomeId: string;
  slug?: string;
  title: string;
  initialProbabilityBps: number;
  bestBidAtoms: number | null;
  bestAskAtoms: number | null;
  lastPriceAtoms: number | null;
  /** Absent from an API that predates the field; treated as "no change reported". */
  priceChangeAtoms?: number | null;
}

interface BackendEconomicRelease {
  variant: "Increase" | "Decrease" | "Unchanged";
  country: string;
  eventName: string;
  eventType: string;
  publishTime: string;
  forecastValueRaw: string;
  previousValueRaw: string;
  actualValueRaw: string | null;
  result: "Up" | "Down" | "Unchanged" | null;
  epsilon: number;
}

/** Mirrors `NaturalEarthquakeMarketDto`. Probabilities arrive in basis points and are kept in that unit. */
interface BackendNaturalEarthquake {
  kind: "MaximumMagnitude" | "EarthquakeCount";
  countryCode: string;
  countryNameEn: string;
  countryNameRu: string;
  countryLocativeRu: string;
  periodStart: string;
  periodEnd: string;
  threshold: number;
  minimumMagnitude: number;
  rawProbabilityBps: number;
  baseProbabilityBps: number;
  thresholdSource: "History" | "LastKnownGood" | "Default";
  historyMonths: number;
  geoVersion: string;
  conditionMetAt: string | null;
  observedMaximumMagnitude: number | null;
  observedCount: number | null;
  result: boolean | null;
}

/** Mirrors `NaturalWeatherMarketDto`. `targetDate` is a plain local calendar day, not an instant. */
interface BackendNaturalWeather {
  kind: "MaximumTemperature" | "MinimumTemperature";
  cityCode: string;
  cityNameEn: string;
  cityNameRu: string;
  cityLocativeRu: string;
  countryCode: string;
  countryNameEn: string;
  countryNameRu: string;
  targetDate: string;
  timeZoneId: string;
  localDayStart: string;
  localDayEnd: string;
  thresholdCelsius: number;
  forecastCelsius: number;
  rawProbabilityBps: number;
  baseProbabilityBps: number;
  probabilitySource: "Ensemble" | "Fallback";
  fallbackReason: "None" | "EnsembleUnavailable" | "EnsembleInsufficientMembers";
  fallbackDetail: string | null;
  ensembleMembers: number;
  ensembleModel: string;
  actualCelsius: number | null;
  result: boolean | null;
}

/** Mirrors `FootballMatchMarketDto`. Scores stay null until two Odds API readings agree. */
interface BackendFootballMatch {
  variant: "Home" | "Draw" | "Away";
  sportKey: string;
  leagueTitleEn: string;
  leagueTitleRu: string;
  homeTeam: string;
  awayTeam: string;
  commenceTime: string;
  externalEventId: string;
  probabilitySource: "ConsensusOdds" | "Fallback";
  homeScore: number | null;
  awayScore: number | null;
  result: "Home" | "Draw" | "Away" | null;
}

interface BackendMarket {
  tradingFees?: MarketDetail["tradingFees"];
  tradingMode?: MarketDetail["tradingMode"];
  minimumOrderAtoms?: number;
  maximumOrderAtoms?: number;
  priceTickAtoms?: number;
  smartMmQuote?: MarketDetail["smartMmQuote"];
  id: string;
  eventId: string;
  slug: string;
  title: string;
  rules: string;
  template: string;
  status: string;
  opensAt: string;
  closesAt: string;
  tradingClosesAt: string | null;
  tradingEndedAt?: string | null;
  expectedResolutionAt: string | null;
  sourceProvider: string | null;
  sourceSymbol: string | null;
  sourceInterval: string | null;
  strikePrice: number | null;
  bookVersion: number;
  volumeAtoms: number;
  /** Absent from an API that predates the field, which the adapter reports as "no data", never as zero. */
  volume24hAtoms?: number;
  priceChangeSince?: string | null;
  traderCount: number;
  liquidityAtoms: number;
  outcomes: BackendOutcome[];
  recentTrades: BackendRecentTrade[];
  economicRelease: BackendEconomicRelease | null;
  naturalEarthquake?: BackendNaturalEarthquake | null;
  naturalWeather?: BackendNaturalWeather | null;
  footballMatch?: BackendFootballMatch | null;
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
  participantQuantity?: number;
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
  isSuperAdmin?: boolean;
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

interface BackendProfileEquity {
  handle: string;
  points: ProfileEquityPoint[];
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
  totalFeeAtoms?: number;
  fillCount?: number;
  fills?: AccountOrder["fills"];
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
  feeModel?: "ProbabilityWeighted" | "ExecutedNotional" | null;
  feeAtoms?: number;
  appliedFeeRate?: number;
  feeProfileId: string | null;
  feeProfileRevision?: number;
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

function mapMarketGrouping(grouping: string | undefined): MarketGroupingKind {
  switch (grouping) {
    case "MutuallyExclusive": return "mutually_exclusive";
    case "Independent": return "independent";
    default: return "none";
  }
}

function mapDiscoveryEvent(event: BackendEvent): DiscoveryEvent {
  return {
    id: event.id,
    title: event.title,
    grouping: mapMarketGrouping(event.grouping),
    seriesKey: event.seriesKey,
    marketCount: event.marketCount,
  };
}

function mapMarketKind(template: string | undefined): MarketKind {
  if (template === "PriceDirection") return "price_direction";
  if (template === "EconomicRelease") return "economic_release";
  if (template === "NaturalEarthquake") return "natural_earthquake";
  if (template === "NaturalWeather") return "natural_weather";
  if (template === "FootballMatch") return "football_match";
  return "manual";
}

/** The API only reports these facts once the release has a numeric forecast and previous value. */
function economicReleaseFacts(market: Pick<BackendMarket, "template" | "economicRelease">): BackendEconomicRelease | null {
  return market.template === "EconomicRelease" && market.economicRelease ? market.economicRelease : null;
}

/** Only one natural family is ever present, and only for its own template. */
function naturalEarthquakeFacts(market: Pick<BackendMarket, "template" | "naturalEarthquake">): NaturalEarthquakeFacts | null {
  return market.template === "NaturalEarthquake" && market.naturalEarthquake ? market.naturalEarthquake : null;
}

function naturalWeatherFacts(market: Pick<BackendMarket, "template" | "naturalWeather">): NaturalWeatherFacts | null {
  return market.template === "NaturalWeather" && market.naturalWeather ? market.naturalWeather : null;
}

function footballMatchFacts(market: Pick<BackendMarket, "template" | "footballMatch">): FootballMatchFacts | null {
  return market.template === "FootballMatch" && market.footballMatch ? market.footballMatch : null;
}

function localizeKnownOutcomeTitle(title: string, locale: Locale): string {
  return displayOutcomeTitle(title, locale);
}

function mapOutcome(outcome: BackendOutcome, index: number, locale: Locale, automatic: boolean): Outcome {
  const title = automatic ? localizeKnownOutcomeTitle(outcome.title, locale) : outcome.title;
  return {
    id: outcome.outcomeId,
    label: title,
    shortLabel: title,
    probability: probabilityFromOutcome(outcome),
    bestAskAtoms: outcome.bestAskAtoms ?? null,
    priceChange: typeof outcome.priceChangeAtoms === "number" ? outcome.priceChangeAtoms / 100 : null,
    color: OUTCOME_COLORS[index % OUTCOME_COLORS.length],
  };
}

function mapResolutionSummary(resolution: BackendMarket["resolution"]): MarketSummary["resolution"] {
  if (!resolution) return null;
  return {
    winningOutcomeId: resolution.winningOutcomeId,
    payouts: resolution.payouts.map((payout) => ({ outcomeId: payout.outcomeId, payout: atomsToVusd(payout.payoutAtoms) })),
  };
}

function displaySymbol(market: Pick<BackendMarket, "sourceSymbol" | "slug">): string | null {
  return displaySourceSymbol(market.sourceSymbol, market.slug);
}

function localizedCategoryTitle(category: BackendCategory | undefined, locale: Locale): string | undefined {
  return category ? localizedCategoryLabel(category.slug, locale, category.title) : undefined;
}

function localizedAutomaticTitle(market: Pick<BackendMarket, "template" | "sourceSymbol" | "slug" | "title" | "strikePrice" | "opensAt" | "expectedResolutionAt" | "economicRelease" | "naturalEarthquake" | "naturalWeather" | "footballMatch">, locale: Locale): string {
  const release = economicReleaseFacts(market);
  if (release) return economicReleaseTitle(release, locale);
  const earthquake = naturalEarthquakeFacts(market);
  if (earthquake) return naturalEarthquakeTitle(earthquake, locale);
  const weather = naturalWeatherFacts(market);
  if (weather) return naturalWeatherTitle(weather, locale);
  const football = footballMatchFacts(market);
  if (football) return footballTitle(football, locale);
  return localizedPriceDirectionTitle(market, locale);
}

function localizeKnownMarketTitle(title: string, locale: Locale): string {
  return localizedPriceDirectionTitle({ title, template: "PriceDirection" }, locale);
}

function automaticRules(market: BackendMarket, locale: Locale): string[] | null {
  const release = economicReleaseFacts(market);
  if (release) return economicReleaseRules(release, market.closesAt, locale);
  const earthquake = naturalEarthquakeFacts(market);
  if (earthquake) {
    return naturalEarthquakeRules(earthquake, {
      closesAt: market.closesAt,
      expectedResolutionAt: market.expectedResolutionAt,
    }, locale);
  }
  const weather = naturalWeatherFacts(market);
  if (weather) {
    return naturalWeatherRules(weather, {
      tradingClosesAt: market.tradingClosesAt,
      closesAt: market.closesAt,
      expectedResolutionAt: market.expectedResolutionAt,
    }, locale);
  }
  const football = footballMatchFacts(market);
  if (football) return footballRules(football, market.tradingClosesAt, market.expectedResolutionAt, locale);
  if (market.template !== "PriceDirection") return null;
  return priceDirectionRules(market, locale);
}

function mapMarketReference(market: Pick<BackendMarket, "sourceProvider" | "sourceSymbol" | "sourceInterval">): MarketSummary["reference"] {
  return market.sourceProvider && market.sourceSymbol && market.sourceInterval ? {
    provider: market.sourceProvider,
    symbol: market.sourceSymbol,
    interval: market.sourceInterval,
  } : null;
}

function mapMarketSummary(market: BackendMarket, context: MarketMappingContext, locale: Locale): MarketSummary {
  const tradingAsOf = Date.now();
  const predictionEvent = context.events.get(market.eventId);
  const category = predictionEvent ? context.categories.get(predictionEvent.categoryId) : undefined;
  const template = market.template;
  const release = economicReleaseFacts(market);
  const earthquake = naturalEarthquakeFacts(market);
  const weather = naturalWeatherFacts(market);
  const football = footballMatchFacts(market);
  const automatic = template === "PriceDirection" || release !== null || earthquake !== null || weather !== null || football !== null;
  const status = mapMarketStatus(market.status);
  const resolution = mapResolutionSummary(market.resolution);
  const outcomes = applyResolvedOutcomePresentation(
    market.outcomes.map((outcome, index) => mapOutcome(outcome, index, locale, automatic)),
    status,
    resolution,
  );
  const familyEyebrow = release
    ? economicReleaseEyebrow(release, locale)
    : earthquake
      ? naturalEarthquakeEyebrow(earthquake, locale)
      : weather
        ? naturalWeatherEyebrow(weather, locale)
        : football
          ? footballEyebrow(football, locale)
          : template === "PriceDirection"
            ? priceDirectionPeriodLabel(market, locale)
            : predictionEvent?.title;
  const eyebrow = [localizedCategoryTitle(category, locale), familyEyebrow];
  return {
    id: market.id,
    slug: market.slug,
    eventId: market.eventId,
    eyebrow: eyebrow.filter(Boolean).join(" · "),
    title: localizedAutomaticTitle(market, locale),
    category: category?.slug ?? "other",
    kind: mapMarketKind(template),
    status,
    opensAt: market.opensAt,
    closesAt: market.closesAt,
    tradingClosesAt: market.tradingClosesAt,
    tradingEndedAt: market.tradingEndedAt,
    tradingAsOf,
    acceptsOrders: marketAcceptsOrders(status, market.opensAt, market.closesAt, market.tradingClosesAt, tradingAsOf, market.tradingEndedAt),
    outcomes,
    volume: atomsToVusd(market.volumeAtoms),
    volume24h: typeof market.volume24hAtoms === "number" ? atomsToVusd(market.volume24hAtoms) : null,
    priceChangeSince: market.priceChangeSince ?? null,
    traders: market.traderCount,
    liquidity: atomsToVusd(market.liquidityAtoms),
    featured: context.featuredIds?.has(market.id) ?? false,
    sparkline: [],
    strikePrice: market.strikePrice,
    reference: mapMarketReference(market),
    resolution,
    economicRelease: release,
    naturalEarthquake: earthquake,
    naturalWeather: weather,
    footballMatch: football,
  };
}

/**
 * Event copy for an automated family is composed from the facts of its first market, because the backend authors the
 * event description in Russian only.
 */
function localizedEventDescription(
  first: MarketSummary | undefined,
  authoredDescription: string | null,
  locale: Locale,
): string | null {
  if (first?.economicRelease) {
    return localizedEconomicReleaseEventDescription(first.economicRelease, authoredDescription, locale);
  }
  if (first?.footballMatch) {
    return localizedFootballEventDescription(first.footballMatch, authoredDescription, locale);
  }
  return localizedNaturalEventDescription(first?.naturalEarthquake, first?.naturalWeather, authoredDescription, locale);
}

function mapBookLevels(levels: BackendBookLevel[]): OrderBookLevel[] {
  let cumulative = 0;
  return levels.map((level) => {
    cumulative += level.quantity;
    return {
      price: atomsToVusd(level.priceAtoms),
      quantity: level.quantity,
      participantQuantity: level.participantQuantity ?? 0,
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
    // The catalog, leaderboard and session belong to the white label of the page being rendered (ADR 0004).
    headers.set(whiteLabelHeader, await serverWhiteLabelToken());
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
    const mappedAll = markets.map((market) => mapMarketSummary(market, context, locale));
    const mappedMarkets = selectHomeDiscoveryMarkets(mappedAll, featuredOrder);
    const visibleIds = new Set(mappedMarkets.map((market) => market.id));
    const eventById = new Map(events.map((event) => [event.id, event]));
    const countByCategory = new Map<string, number>();
    for (const market of markets) {
      if (!visibleIds.has(market.id)) continue;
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
      events: events.filter((event) => mappedMarkets.some((market) => market.eventId === event.id)).map(mapDiscoveryEvent),
      platformStats: {
        volume24h: sumVolume24h(mappedAll),
        openMarkets: mappedMarkets.filter((market) => market.acceptsOrders).length,
        tradersOnline: null,
      },
      pulse: mappedMarkets.slice(0, 4).map((market) => ({
        id: market.id,
        label: market.outcomes[0] ? `${market.outcomes[0].shortLabel} · ${market.title}` : market.title,
        value: market.outcomes[0]?.probability ?? 50,
        change: market.outcomes[0]?.priceChange ?? null,
        changePeriod: priceChangePeriod(market.priceChangeSince, market.opensAt),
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

  async getEvent(eventId: string): Promise<EventDetail | null> {
    const locale = await getServerLocale();
    let raw: BackendEventDetail;
    try {
      raw = await this.request<BackendEventDetail>(`/events/${encodeURIComponent(eventId)}`);
    } catch (error) {
      if (error instanceof BackendApiError && error.status === 404) return null;
      throw error;
    }
    const categories = await this.request<BackendCategory[]>("/catalog/categories");
    const context: MarketMappingContext = {
      events: new Map([[raw.id, { ...raw, marketCount: raw.markets.length }]]),
      categories: new Map(categories.map((category) => [category.id, category])),
    };
    const markets = raw.markets.map((market) => mapMarketSummary(market, context, locale));
    return {
      id: raw.id,
      slug: raw.slug,
      title: markets[0]?.footballMatch ? footballEventTitle(markets[0].footballMatch, locale) : raw.title,
      description: localizedEventDescription(markets[0], raw.description, locale),
      grouping: mapMarketGrouping(raw.grouping),
      seriesKey: raw.seriesKey,
      markets,
    };
  }

  async getWhiteLabelPreview(id: string): Promise<WhiteLabelPreview | null> {
    try {
      const raw = await this.request<BackendWhiteLabelPreview>(`/whitelabels/preview/${encodeURIComponent(id)}`);
      return mapWhiteLabelPreview(raw);
    } catch (error) {
      if (error instanceof BackendApiError && error.status === 404) return null;
      throw error;
    }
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
    const providerKey = rawMarket.sourceProvider?.trim().toLocaleLowerCase("en");
    const provider = providerKey === "mock"
        ? pick(locale, "Детерминированный demo-источник", "Deterministic demo source")
        : sourceProviderLabel(rawMarket.sourceProvider);
    const sourceParts = [provider, displaySymbol(rawMarket), rawMarket.sourceInterval].filter(Boolean);

    const earthquake = summary.naturalEarthquake ?? null;
    const weather = summary.naturalWeather ?? null;
    const football = summary.footballMatch ?? null;
    const naturalEventTitle = earthquake
      ? naturalEarthquakeEventTitle(earthquake, locale)
      : weather ? naturalWeatherEventTitle(weather, locale) : null;
    const naturalDescription = earthquake
      ? naturalEarthquakeDescription(earthquake, locale)
      : weather ? naturalWeatherDescription(weather, locale) : null;
    // Earthquakes observe the whole traded month; a temperature market observes the local day the API reports.
    const naturalObservationStartsAt = earthquake ? earthquake.periodStart : weather?.localDayStart ?? null;
    const naturalObservationEndsAt = earthquake ? earthquake.periodEnd : weather?.localDayEnd ?? null;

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
      tradingFees: rawMarket.tradingFees ?? null,
      tradingMode: rawMarket.tradingMode ?? "ClassicMm",
      minimumOrderAtoms: rawMarket.minimumOrderAtoms ?? 100,
      maximumOrderAtoms: rawMarket.maximumOrderAtoms ?? 250_000,
      priceTickAtoms: rawMarket.priceTickAtoms ?? 1,
      smartMmQuote: rawMarket.smartMmQuote ?? null,
      eventTitle: summary.economicRelease
        ? economicReleaseEventTitle(summary.economicRelease, locale)
        : football
          ? footballEventTitle(football, locale)
          : naturalEventTitle
            ?? (summary.kind === "price_direction"
              ? isTwelveDataProvider(rawMarket.sourceProvider)
                ? pick(locale, "Автоматические рынки Forex и CFD", "Forex & CFD automatic markets")
                : pick(locale, "Автоматические рынки криптовалют", "Automatic cryptocurrency markets")
              : predictionEvent?.title ?? localizedCategoryTitle(category, locale) ?? pick(locale, "Рынок прогнозов", "Prediction market")),
      description: summary.economicRelease
        ? economicReleaseDescription(summary.economicRelease, locale)
        : football
          ? footballDescription(football, locale)
          : naturalDescription
            ?? (summary.kind === "price_direction"
              ? priceDirectionDescription(rawMarket, locale)
              : predictionEvent?.description ?? pick(locale, "Описание события не указано.", "No event description was provided.")),
      rules,
      sourceLabel: sourceParts.length > 0 ? sourceParts.join(" · ") : pick(locale, "Источник определяется условиями рынка", "The source is defined by the market rules"),
      sourceUrlLabel: sourceParts.length > 0 ? pick(locale, "Параметры источника зафиксированы", "Source parameters are fixed") : pick(locale, "Источник описан в условиях", "The source is described in the rules"),
      reference: mapMarketReference(rawMarket),
      observationStartsAt: summary.economicRelease
        ? rawMarket.closesAt
        : football
          ? football.commenceTime
          : naturalObservationStartsAt
            ?? (summary.kind === "price_direction" ? (rawMarket.strikePrice != null ? rawMarket.opensAt : rawMarket.closesAt) : null),
      observationEndsAt: summary.economicRelease
        ? rawMarket.expectedResolutionAt ?? null
        : football
          ? rawMarket.expectedResolutionAt ?? null
          : naturalObservationEndsAt
            ?? (summary.kind === "price_direction" ? rawMarket.expectedResolutionAt ?? null : null),
      challengeWindowMinutes: 5,
      resolvedAt: summary.economicRelease || earthquake || weather || football
        ? rawMarket.expectedResolutionAt ?? null
        : summary.kind === "price_direction" ? rawMarket.expectedResolutionAt ?? null : null,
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

  private async getAccountOrders(): Promise<BackendOrder[]> {
    const pageSize = 200;
    const active = new Map<string, BackendOrder>();
    let cursor = "";
    do {
      const after = cursor ? `&afterId=${encodeURIComponent(cursor)}` : "";
      const page = await this.request<BackendOrder[]>(`/account/orders?activeOnly=true&take=${pageSize}${after}`, true);
      const last = page.at(-1);
      if (!last || active.has(last.id)) break;
      for (const row of page) active.set(row.id, row);
      if (page.length < pageSize) break;
      cursor = last.id;
    } while (cursor);
    const recent = await this.request<BackendOrder[]>(`/account/orders?take=${pageSize}`, true);
    for (const row of recent) active.set(row.id, row);
    return [...active.values()].sort((a, b) => b.createdAt.localeCompare(a.createdAt) || b.id.localeCompare(a.id));
  }

  async getPortfolio(): Promise<PortfolioSnapshot> {
    const locale = await getServerLocale();
    const [user, wallet, positions, orders, fills, ledger] = await Promise.all([
      this.request<BackendAuthenticatedUser>("/auth/me", true),
      this.request<BackendWallet>("/account/wallet", true),
      this.request<BackendPosition[]>("/account/portfolio", true),
      this.getAccountOrders(),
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
        timeInForce: order.timeInForce === "ImmediateOrCancel" ? "IOC" : order.timeInForce === "FillOrKill" ? "FOK" : "GTC",
        remaining: order.remainingQuantity,
        closedAt: order.closedAt,
        totalFeeAtoms: order.totalFeeAtoms ?? null,
        fillCount: order.fillCount ?? order.fills?.length ?? 0,
        fills: order.fills ?? [],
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
      feeAtoms: fill.feeAtoms ?? null,
      appliedFeeRate: fill.appliedFeeRate ?? null,
      feeProfileId: fill.feeProfileId,
      feeProfileRevision: fill.feeProfileRevision ?? null,
      feeModel: fill.feeModel ?? null,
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
          id: market.marketId ?? market.id ?? `${payload.handle}-${index}`,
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

  async getPublicProfileEquity(handle: string): Promise<PricePoint[]> {
    try {
      const payload = await this.request<BackendProfileEquity>(`/profiles/${encodeURIComponent(handle)}/equity`);
      return profileEquityCurve(payload.points ?? []);
    } catch (error) {
      if (error instanceof BackendApiError && error.status === 404) return [];
      throw error;
    }
  }
}

class LocalPredictionMarketAdapter implements PredictionMarketApi {
  private async locale() { return getServerLocale(); }

  async getWhiteLabelPreview(id: string): Promise<WhiteLabelPreview | null> {
    const brand = whiteLabelPreviews.find((candidate) => candidate.id === id);
    return brand ? safeBrandAssets(brand) : null;
  }

  private localizeMarket<T extends MarketSummary>(market: T, locale: Locale): T {
    market = {
      ...market,
      outcomes: applyResolvedOutcomePresentation(market.outcomes, market.status, market.resolution ?? null),
    };
    if (locale === "ru") return market;
    if (market.economicRelease) {
      const facts = market.economicRelease;
      return {
        ...market,
        eyebrow: ["Economy", economicReleaseEyebrow(facts, locale)].join(" \u00b7 "),
        title: economicReleaseTitle(facts, locale),
        outcomes: market.outcomes.map((outcome) => ({
          ...outcome,
          label: outcome.id.endsWith("-no") ? "No" : "Yes",
          shortLabel: outcome.id.endsWith("-no") ? "No" : "Yes",
        })),
      };
    }
    if (market.naturalEarthquake || market.naturalWeather) {
      const earthquake = market.naturalEarthquake ?? null;
      const weather = market.naturalWeather ?? null;
      return {
        ...market,
        eyebrow: [
          "Natural",
          earthquake ? naturalEarthquakeEyebrow(earthquake, locale) : naturalWeatherEyebrow(weather!, locale),
        ].join(" \u00b7 "),
        title: earthquake ? naturalEarthquakeTitle(earthquake, locale) : naturalWeatherTitle(weather!, locale),
        outcomes: market.outcomes.map((outcome) => ({
          ...outcome,
          label: outcome.id.endsWith("-no") ? "No" : "Yes",
          shortLabel: outcome.id.endsWith("-no") ? "No" : "Yes",
        })),
      };
    }
    if (market.footballMatch) {
      const facts = market.footballMatch;
      return {
        ...market,
        eyebrow: ["Sports", footballEyebrow(facts, locale)].join(" \u00b7 "),
        title: footballTitle(facts, locale),
        outcomes: market.outcomes.map((outcome) => ({
          ...outcome,
          label: outcome.id.endsWith("-no") ? "No" : "Yes",
          shortLabel: outcome.id.endsWith("-no") ? "No" : "Yes",
        })),
      };
    }
    if (market.kind !== "price_direction") return market;
    const symbol = /btc/i.test(market.slug) ? "BTC/USDT" : /eth/i.test(market.slug) ? "ETH/USDT" : "Crypto";
    return {
      ...market,
      eyebrow: `${symbol} · 1 hour · Binance Spot`,
      title: localizedPriceDirectionTitle({ title: market.title, template: "PriceDirection", slug: market.slug }, locale),
      outcomes: market.outcomes.map((outcome) => ({
        ...outcome,
        label: outcome.id.includes("not-up") ? "No" : "Yes",
        shortLabel: outcome.id.includes("not-up") ? "No" : "Yes",
      })),
    };
  }

  async getHome() {
    const locale = await this.locale();
    const featuredOrder = new Map(
      homeSnapshot.markets.filter((market) => market.featured).map((market, index) => [market.id, index]),
    );
    const sourceMarkets = locale === "ru"
      ? homeSnapshot.markets
      : homeSnapshot.markets.map((market) => this.localizeMarket(market, locale));
    const markets = selectHomeDiscoveryMarkets(sourceMarkets, featuredOrder);
    const events = homeSnapshot.events.filter((event) => markets.some((market) => market.eventId === event.id));
    return {
      ...homeSnapshot,
      categories: homeSnapshot.categories.map((category) => ({
        ...category,
        // Mirrors localizedCategoryTitle so the mock category bar reads the same as the live one.
        label: locale === "en"
          ? category.slug === "all"
            ? "All markets"
            : category.slug === "crypto"
              ? "Crypto · 1 hour"
              : category.slug === "economy"
                ? "Economy"
                : category.slug === "natural"
                  ? "Natural"
                  : category.slug === "sports"
                    ? "Sports"
                    : category.label
          : category.label,
      })),
      markets,
      events,
      pulse: markets.slice(0, 2).map((market) => ({
        id: market.id,
        label: market.eyebrow.replace(" · Binance Spot", ""),
        value: market.outcomes[0].probability,
        change: market.outcomes[0].priceChange,
        changePeriod: priceChangePeriod(market.priceChangeSince, market.opensAt),
        slug: market.slug,
      })),
    };
  }

  async getMarket(slug: string) {
    const market = marketDetails[slug];
    if (!market) return null;
    const locale = await this.locale();
    const localized = { ...this.localizeMarket(market, locale), tradingAsOf: Date.now() };
    if (locale === "ru") return localized;
    if (localized.economicRelease) {
      return {
        ...localized,
        eventTitle: economicReleaseEventTitle(localized.economicRelease, locale),
        description: economicReleaseDescription(localized.economicRelease, locale),
        rules: economicReleaseRules(localized.economicRelease, localized.closesAt, locale),
        sourceUrlLabel: "Two agreeing calendar confirmations",
      };
    }
    if (localized.naturalEarthquake) {
      const facts = localized.naturalEarthquake;
      return {
        ...localized,
        eventTitle: naturalEarthquakeEventTitle(facts, locale),
        description: naturalEarthquakeDescription(facts, locale),
        rules: naturalEarthquakeRules(facts, {
          closesAt: localized.closesAt,
          expectedResolutionAt: localized.resolvedAt,
        }, locale),
        sourceUrlLabel: "Two agreeing USGS confirmations",
      };
    }
    if (localized.naturalWeather) {
      const facts = localized.naturalWeather;
      return {
        ...localized,
        eventTitle: naturalWeatherEventTitle(facts, locale),
        description: naturalWeatherDescription(facts, locale),
        rules: naturalWeatherRules(facts, {
          tradingClosesAt: localized.tradingClosesAt ?? null,
          closesAt: localized.closesAt,
          expectedResolutionAt: localized.resolvedAt,
        }, locale),
        sourceUrlLabel: "Two agreeing Open-Meteo confirmations",
      };
    }
    if (localized.footballMatch) {
      const facts = localized.footballMatch;
      return {
        ...localized,
        eventTitle: footballEventTitle(facts, locale),
        description: footballDescription(facts, locale),
        rules: footballRules(facts, localized.tradingClosesAt, localized.resolvedAt, locale),
        sourceUrlLabel: "Two agreeing Odds API score readings",
      };
    }
    return {
      ...localized,
      eventTitle: `${localized.reference?.symbol.replace("-", "/") ?? "Crypto"} · hourly market`,
      description: "The strike price is captured when the market is created and never changes. UP wins only when the final Binance Spot price is strictly above that strike; a tie or a lower final price means NOT_UP wins. Betting closes after 70% of the period.",
      rules: [
        "The observation period above is shown in your browser’s time zone.",
        `Source: the final Binance Spot one-hour candle for ${localized.reference?.symbol.replace("-", "") ?? "the selected symbol"}, verified by a repeated request.`,
        "The captured strike never changes. UP wins when the final price is strictly above it. NOT_UP wins when the final price is lower or equal.",
        "Betting closes after 70% of the period. A five-minute review window follows the preliminary result.",
      ],
      sourceUrlLabel: "Two matching confirmations for the exact one-hour interval",
    };
  }

  async getMarketById(id: string) {
    const market = Object.values(marketDetails).find((item) => item.id === id);
    return market ? this.getMarket(market.slug) : null;
  }

  async getEvent(eventId: string): Promise<EventDetail | null> {
    const locale = await this.locale();
    const snapshot = await this.getHome();
    const event = snapshot.events.find((item) => item.id === eventId);
    if (!event) return null;
    const markets = snapshot.markets.filter((market) => market.eventId === eventId);
    if (markets.length === 0) return null;
    return {
      id: event.id,
      slug: event.id,
      title: event.title,
      description: localizedEventDescription(markets[0], null, locale),
      grouping: event.grouping,
      seriesKey: event.seriesKey,
      markets,
    };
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
  async getPublicProfileEquity(handle: string): Promise<PricePoint[]> {
    const profile = profiles[handle.toLowerCase()];
    return profile ? profile.equityCurve.map((point) => ({ ...point })) : [];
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
