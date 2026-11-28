import { safeBrandAssets } from "../../../shared/asset-url";
import "server-only";
import { cookies, headers } from "next/headers";
import type { AdminSession } from "./auth-api";
import { adminWhiteLabelCookie, withWhiteLabelFilter } from "./white-label-scope";
import { redirect } from "next/navigation";
import type {
  AdminDispute,
  AdminApi,
  AuditEntry,
  DashboardData,
  EventSummary,
  JobSummary,
  MarketMonitor,
  NaturalConfig,
  FootballListOptions,
  FootballOddsDashboard,
  FootballProtocolView,
  GroupReviewView,
  NaturalEarthquakeDashboard,
  NaturalOccurrenceStatus,
  NaturalWeatherDashboard,
  ResolutionCandidate,
  ResolutionCorrectionSummary,
  ResolutionIncidentSummary,
  WhiteLabelCatalog,
  WhiteLabelSummary,
} from "./admin-types";
import {
  auditRows,
  dashboardData,
  eventRows,
  footballOddsDashboard,
  jobRows,
  marketMonitor,
  marketRows,
  naturalConfig,
  naturalEarthquakeDashboard,
  naturalWeatherDashboard,
  resolutionRows,
  whiteLabelCatalog,
} from "./mock-data";
import { eventTypeOf } from "./catalog-localization";
import { mockClientData } from "./client-operations-mock";
import { mapMarketMakingSnapshot, type BackendMarketMakingSnapshot } from "./market-making";
import { createMockMarketMakingSnapshot } from "./market-making-mock";
import { createMockTradingFeeSnapshot } from "./trading-fees-mock";
import type { TradingFeeSnapshot } from "./trading-fees";
import type { TradingPilotSnapshot } from "./trading-pilot";
import { tradingPilotSnapshot } from "./trading-pilot-mock";
import type { AutomaticSnapshot } from "./automatic-market-making";
import { createMockAutomaticSnapshot } from "./automatic-market-making-mock";

class MockAdminApi implements AdminApi {
  async getTradingPilot() { return tradingPilotSnapshot; }
  async getAutomaticMarketMaking() { return createMockAutomaticSnapshot(); }
  async getTradingFees() { return createMockTradingFeeSnapshot(); }
  async getMarketMaking() { return createMockMarketMakingSnapshot(); }
  async getDashboard(): Promise<DashboardData> {
    return dashboardData;
  }

  async getWhiteLabels(): Promise<WhiteLabelCatalog> {
    return { ...whiteLabelCatalog, items: whiteLabelCatalog.items.map(brand => safeBrandAssets(brand)) };
  }

  async getWhiteLabel(id: string): Promise<WhiteLabelSummary | null> {
    const brand = whiteLabelCatalog.items.find((item) => item.id === id);
    return brand ? safeBrandAssets(brand) : null;
  }

  async getEvents(options?: { type?: string }): Promise<EventSummary[]> {
    const type = options?.type && options.type !== "all" ? options.type : null;
    return type ? eventRows.filter((event) => eventTypeOf(event) === type) : eventRows;
  }

  async getEvent(id: string): Promise<EventSummary | null> {
    return eventRows.find((event) => event.id === id) ?? null;
  }

  async getMarket(id: string, options?: { openOrdersPage?: number; openOrdersPageSize?: number }): Promise<MarketMonitor> {
    const football = footballOddsDashboard.matches.find(match => match.markets.some(row => row.marketId === id));
    const variant = football?.markets.find(row => row.marketId === id);
    const eventMarket = football && eventRows.find(event => event.id === football.predictionEventId)?.markets?.find(row => row.id === id);
    const market: MarketMonitor["market"] = football && variant && eventMarket ? {
      id, eventId: football.predictionEventId ?? undefined, eventTitle: `${football.homeTeam} — ${football.awayTeam}`, title: variant.title,
      category: football.leagueTitle, categorySlug: "sports", template: "FootballMatch",
      status: ["Closed", "Resolving"].includes(variant.status) ? "resolution_pending" : variant.status.toLowerCase() as MarketMonitor["market"]["status"],
      yesPrice: 50, noPrice: 50, volumeAtoms: eventMarket.volumeAtoms, volumeVusd: eventMarket.volumeVusd, openOrders: eventMarket.openOrders, closeAt: variant.closesAt, expectedResolutionAt: variant.expectedResolutionAt, risk: "neutral",
    } : marketRows.find(candidate => candidate.id === id) ?? { ...marketMonitor.market, id };
    if (market.openOrders === 0) {
      return {
        ...marketMonitor,
        market,
        sequence: 0,
        yesBids: [],
        yesAsks: [],
        books: [],
        volumePoints: [],
        probabilityPoints: [],
        openOrdersTotal: 0,
        openOrdersPage: 1,
        openOrdersPageSize: Math.max(1, options?.openOrdersPageSize ?? 50),
        openOrdersHasMore: false,
        openOrderHumanParticipantsTotal: 0,
        openOrders: [],
        fills: [],
        mm: { ...marketMonitor.mm, fairValue: market.yesPrice },
      };
    }

    const asset = market.sourceSymbol?.toLocaleLowerCase("en").replace("usdt", "") || "btc";
    const mapActor = (actor: NonNullable<MarketMonitor["fills"][number]["makerActor"]>) =>
      actor.user ? actor : { ...actor, accountName: `system:mm:${asset}-hourly` };
    const baseOpenOrders = marketMonitor.openOrders.map((order) => {
      const actor = mapActor({ accountId: order.accountId, accountKind: order.accountKind, accountName: order.accountName, user: order.user });
      return {
        ...order,
        outcomeId: order.outcomeId.replace("btc", asset),
        accountId: actor.accountId,
        accountKind: actor.accountKind,
        accountName: actor.accountName,
        user: actor.user,
      };
    });
    const allOpenOrders = Array.from({ length: market.openOrders }, (_, index) => {
      const order = baseOpenOrders[index % baseOpenOrders.length];
      return {
        ...order,
        id: index < baseOpenOrders.length ? order.id : `${order.id}_${index + 1}`,
        createdAt: new Date(Date.parse(order.createdAt) - index * 1_000).toISOString(),
      };
    }).sort((left, right) => Date.parse(right.createdAt) - Date.parse(left.createdAt));
    const openOrdersPageSize = Math.min(200, Math.max(1, options?.openOrdersPageSize ?? 50));
    const openOrdersTotalPages = Math.max(1, Math.ceil(allOpenOrders.length / openOrdersPageSize));
    const openOrdersPage = Math.min(openOrdersTotalPages, Math.max(1, options?.openOrdersPage ?? 1));
    const openOrders = allOpenOrders.slice((openOrdersPage - 1) * openOrdersPageSize, openOrdersPage * openOrdersPageSize);
    const fills = marketMonitor.fills.map((fill) => ({
      ...fill,
      outcomeId: fill.outcomeId?.replace("btc", asset),
      makerActor: fill.makerActor ? mapActor(fill.makerActor) : null,
      takerActor: fill.takerActor ? mapActor(fill.takerActor) : null,
    }));
    return {
      ...marketMonitor,
      market,
      openOrdersTotal: allOpenOrders.length,
      openOrdersPage,
      openOrdersPageSize,
      openOrdersHasMore: openOrdersPage < openOrdersTotalPages,
      openOrderHumanParticipantsTotal: new Set(allOpenOrders.map((order) => order.user?.id).filter(Boolean)).size,
      openOrders,
      fills,
      mm: { ...marketMonitor.mm, fairValue: market.yesPrice,
        inventories: marketMonitor.mm.inventories?.map((item) => ({ ...item, outcomeId: item.outcomeId.replace("btc", asset) })) },
    };
  }

  async getResolutions(): Promise<ResolutionCandidate[]> {
    return resolutionRows;
  }

  async getDisputes(): Promise<AdminDispute[]> {
    return [];
  }

  async getResolutionIncidents(): Promise<ResolutionIncidentSummary[]> {
    return [];
  }

  async getResolutionCorrections(): Promise<ResolutionCorrectionSummary[]> {
    return [];
  }

  async getJobs(): Promise<JobSummary[]> {
    return jobRows;
  }

  async getNaturalEarthquakes(options?: { status?: NaturalOccurrenceStatus; limit?: number }): Promise<NaturalEarthquakeDashboard> {
    const occurrences = naturalEarthquakeDashboard.occurrences
      .filter((occurrence) => !options?.status || occurrence.status === options.status)
      .slice(0, naturalTake(options?.limit));
    return { ...naturalEarthquakeDashboard, occurrences };
  }

  async getNaturalWeather(options?: { status?: NaturalOccurrenceStatus; limit?: number }): Promise<NaturalWeatherDashboard> {
    return {
      occurrences: naturalWeatherDashboard.occurrences
        .filter((occurrence) => !options?.status || occurrence.status === options.status)
        .slice(0, naturalTake(options?.limit)),
    };
  }

  async getNaturalConfig(): Promise<NaturalConfig> {
    return naturalConfig;
  }

  async getGroupReview(): Promise<GroupReviewView | null> {
    // The demo has no accepted release dispute or earthquake with a withdrawn early determination.
    return null;
  }

  async getFootballProtocol(marketId: string): Promise<FootballProtocolView | null> {
    const match = footballOddsDashboard.matches.find(item => item.markets.some(row => row.marketId === marketId));
    if (!match) return null;
    const canPropose = match.markets.length === 3 && match.markets.every(row => row.status === "Closed" &&
      row.expectedResolutionAt && Date.parse(row.expectedResolutionAt) <= Date.now() && !row.resolutionId);
    const proposal = canPropose && match.awaitingConfirmation
      ? { proposalId: "demo-football-proposal", homeScore: 2, awayScore: 1, sourceUrl: "https://example.test/official/match-report", proposedBy: "demo-match-reviewer" }
      : { proposalId: null, homeScore: null, awayScore: null, sourceUrl: null, proposedBy: null };
    return { matchId: match.id, homeTeam: match.homeTeam, awayTeam: match.awayTeam, commenceTime: match.commenceTime,
      canPropose, reviewsPriorResult: false, confirmedBy: null, incidentId: null, previousProtocolId: null, ...proposal };
  }

  async getFootballOdds(options?: FootballListOptions): Promise<FootballOddsDashboard> {
    let matches = footballOddsDashboard.matches.filter(match => !options?.status || match.status === options.status);
    if (options?.protocolQueue) {
      matches = matches.filter(match => match.markets.length && (match.status === "AwaitingScore" || match.status === "Stalled" || match.awaitingConfirmation))
        .filter(match => options.awaitingConfirmation === undefined || Boolean(match.awaitingConfirmation) === options.awaitingConfirmation)
        .sort((a, b) => a.commenceTime.localeCompare(b.commenceTime) || a.id.localeCompare(b.id));
    }
    const start = Math.max(0, options?.offset ?? 0);
    return {
      ...footballOddsDashboard,
      queueTotal: options?.protocolQueue ? matches.length : null,
      matches: matches.slice(start, start + naturalTake(options?.limit)).map(match => ({
        ...match, awaitingConfirmation: match.awaitingConfirmation ?? false,
      })),
    };
  }

  async getAudit(): Promise<AuditEntry[]> {
    return auditRows;
  }
}

/** The API clamps `limit` to 1..500 and defaults to 100; the mock keeps the same window. */
const naturalTake = (limit?: number) => Math.min(500, Math.max(1, limit ?? 100));

const listQuery = (options?: { status?: string; limit?: number; offset?: number; protocolQueue?: boolean; awaitingConfirmation?: boolean }) => {
  const query = new URLSearchParams();
  if (options?.status) query.set("status", options.status);
  if (options?.limit) query.set("limit", String(options.limit));
  if (options?.offset) query.set("offset", String(options.offset));
  if (options?.protocolQueue) query.set("protocolQueue", "true");
  if (options?.awaitingConfirmation !== undefined) query.set("awaitingConfirmation", String(options.awaitingConfirmation));
  return query.size ? `?${query.toString()}` : "";
};

class HttpAdminApi implements AdminApi {
  constructor(private readonly baseUrl: string) {}

  getTradingPilot() { return this.request<TradingPilotSnapshot>("/admin/trading-pilot"); }

  getTradingFees() { return this.request<TradingFeeSnapshot>("/admin/trading-fees"); }

  async getMarketMaking() { return mapMarketMakingSnapshot(await this.request<BackendMarketMakingSnapshot>("/admin/market-making")); }
  getAutomaticMarketMaking() { return this.request<AutomaticSnapshot>("/admin/automatic-market-making"); }

  async clientData<T>(resource: string, query: string) {
    // A platform administrator may narrow every client view to one white label; the API ignores the filter for a
    // white-label administrator, whose scope always comes from the session (ADR 0004).
    const scoped = withWhiteLabelFilter(query, await selectedWhiteLabel());
    const path = `/admin/clients/${resource}${scoped ? `?${scoped}` : ""}`;
    if (resource.startsWith("support/")) return await this.requestOptional<T>(path) as T;
    return this.request<T>(path);
  }

  async session(): Promise<AdminSession | null> {
    const response = await this.fetchResponse("/admin/auth/me", false);
    return response.ok ? response.json() as Promise<AdminSession> : null;
  }

  private async fetchResponse(path: string, redirectOnDenied = true): Promise<Response> {
    const incomingHeaders = await headers();
    const cookie = incomingHeaders.get("cookie");
    const response = await fetch(`${this.baseUrl}${path}`, {
      cache: "no-store",
      headers: {
        Accept: "application/json",
        ...(cookie ? { Cookie: cookie } : {}),
      },
    });

    if (redirectOnDenied && response.status === 401) redirect("/login");
    // A signed-in administrator without the permission sees a notice instead of being sent back to sign in.
    if (redirectOnDenied && response.status === 403) redirect("/forbidden");

    return response;
  }

  private async request<T>(path: string): Promise<T> {
    const response = await this.fetchResponse(path);

    if (!response.ok) {
      throw new Error(`Admin API ${response.status}: ${path}`);
    }

    return response.json() as Promise<T>;
  }

  private async requestOptional<T>(path: string): Promise<T | null> {
    const response = await this.fetchResponse(path);
    if (response.status === 404) return null;
    if (!response.ok) throw new Error(`Admin API ${response.status}: ${path}`);
    return response.json() as Promise<T>;
  }

  getDashboard() {
    return this.request<DashboardData>("/admin/dashboard");
  }

  async getWhiteLabels() {
    const catalog = await this.request<WhiteLabelCatalog>("/admin/whitelabels");
    return { ...catalog, items: catalog.items.map(brand => safeBrandAssets(brand)) };
  }

  async getWhiteLabel(id: string) {
    const brand = await this.requestOptional<WhiteLabelSummary>(`/admin/whitelabels/${encodeURIComponent(id)}`);
    return brand ? safeBrandAssets(brand) : null;
  }

  getEvents(options?: { type?: string }) {
    const query = new URLSearchParams();
    if (options?.type && options.type !== "all") query.set("type", options.type);
    const suffix = query.size ? `?${query.toString()}` : "";
    return this.request<EventSummary[]>(`/admin/events${suffix}`);
  }

  getEvent(id: string) {
    return this.requestOptional<EventSummary>(`/admin/events/${encodeURIComponent(id)}`);
  }

  getMarket(id: string, options?: { openOrdersPage?: number; openOrdersPageSize?: number }) {
    const query = new URLSearchParams();
    if (options?.openOrdersPage) query.set("openOrdersPage", String(options.openOrdersPage));
    if (options?.openOrdersPageSize) query.set("openOrdersPageSize", String(options.openOrdersPageSize));
    const suffix = query.size ? `?${query.toString()}` : "";
    return this.request<MarketMonitor>(`/admin/markets/${encodeURIComponent(id)}/monitor${suffix}`);
  }

  getResolutions() {
    return this.request<ResolutionCandidate[]>("/admin/resolutions/pending");
  }

  getDisputes() {
    return selectedWhiteLabel().then((whiteLabelId) =>
      this.request<AdminDispute[]>(`/admin/disputes?${withWhiteLabelFilter("take=100", whiteLabelId)}`));
  }

  getResolutionIncidents() {
    return this.request<ResolutionIncidentSummary[]>("/admin/resolution-incidents?status=Open&take=100");
  }

  getResolutionCorrections() {
    return this.request<ResolutionCorrectionSummary[]>("/admin/resolution-corrections?status=Proposed&take=100");
  }

  getJobs() {
    return this.request<JobSummary[]>("/admin/jobs");
  }

  getNaturalEarthquakes(options?: { status?: NaturalOccurrenceStatus; limit?: number }) {
    return this.request<NaturalEarthquakeDashboard>(`/admin/natural/earthquakes${listQuery(options)}`);
  }

  getNaturalWeather(options?: { status?: NaturalOccurrenceStatus; limit?: number }) {
    return this.request<NaturalWeatherDashboard>(`/admin/natural/weather${listQuery(options)}`);
  }

  getNaturalConfig() {
    return this.request<NaturalConfig>("/admin/natural/config");
  }

  getGroupReview(marketId: string) {
    return this.requestOptional<GroupReviewView>(`/admin/markets/${encodeURIComponent(marketId)}/group-review`);
  }
  getFootballProtocol(marketId: string) {
    return this.requestOptional<FootballProtocolView>(`/admin/markets/${encodeURIComponent(marketId)}/football-protocol`);
  }

  getFootballOdds(options?: FootballListOptions) {
    return this.request<FootballOddsDashboard>(`/admin/football-odds${listQuery(options)}`);
  }

  getAudit() {
    return this.request<AuditEntry[]>("/admin/audit");
  }
}

export const getAdminApi = (): AdminApi => {
  const baseUrl = process.env.ADMIN_API_URL;
  if (baseUrl) return new HttpAdminApi(baseUrl.replace(/\/$/, ""));
  if (isAdminMockMode()) return new MockAdminApi();
  throw new Error("ADMIN_API_URL is required when admin mock mode is disabled.");
};

export const isAdminApiConfigured = () => Boolean(process.env.ADMIN_API_URL);

async function selectedWhiteLabel(): Promise<string | null> {
  return (await cookies()).get(adminWhiteLabelCookie)?.value ?? null;
}

const mockAdminSession: AdminSession = {
  id: "mock-admin", email: "mock@puls.local", displayName: "Mock Admin", role: "Admin", isSuperAdmin: true,
  whiteLabelId: "6f1b8c9e-0000-4000-8000-000000000001", whiteLabelName: "Premarex", isPlatform: true, permissions: [],
};

/** The signed-in administrator for server rendering, or null when the session is missing. */
export const getAdminSession = async (): Promise<AdminSession | null> => {
  if (isAdminMockMode()) return mockAdminSession;
  const baseUrl = process.env.ADMIN_API_URL;
  if (!baseUrl) return null;
  return new HttpAdminApi(baseUrl.replace(/\/$/, "")).session();
};
export const getClientData = async <T,>(resource: string, query = ""): Promise<T> => {
  if (isAdminMockMode()) return mockClientData(resource, query) as T;
  const baseUrl = process.env.ADMIN_API_URL;
  if (!baseUrl) throw new Error("ADMIN_API_URL is required when admin mock mode is disabled.");
  return new HttpAdminApi(baseUrl.replace(/\/$/, "")).clientData<T>(resource, query);
};
export const isAdminMockMode = () => !isAdminApiConfigured() && (
  process.env.ADMIN_MOCK_MODE?.trim().toLocaleLowerCase("en") === "true" ||
  process.env.NODE_ENV !== "production"
);
