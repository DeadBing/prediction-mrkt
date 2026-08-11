export type Tone = "positive" | "warning" | "danger" | "neutral" | "info";

export type MarketStatus =
  | "draft"
  | "scheduled"
  | "open"
  | "suspended"
  | "closing"
  | "closed"
  | "resolution_pending"
  | "settling"
  | "settled"
  | "cancelled";

export type EventStatus = "draft" | "scheduled" | "live" | "finished";

export interface Metric {
  label: string;
  value: string;
  delta: string;
  tone: Tone;
  detail: string;
  points: number[];
}

export interface QueueSummary {
  id: string;
  title: string;
  description: string;
  count: number;
  sla: string;
  tone: Tone;
  href: string;
}

export interface MarketSummary {
  id: string;
  eventTitle: string;
  title: string;
  category: string;
  status: MarketStatus;
  yesPrice: number;
  noPrice: number;
  volumeAtoms: number;
  volumeVusd: number;
  openOrders: number;
  closeAt: string;
  risk: Tone;
  outcomes?: Array<{
    outcomeId: string;
    slug: string;
    title: string;
    sortOrder: number;
    price: number;
  }>;
}

export interface EventSummary {
  id: string;
  title: string;
  category: string;
  status: EventStatus;
  marketsCount: number;
  liveMarketsCount: number;
  volumeAtoms: number;
  volumeVusd: number;
  startsAt: string;
  owner: string;
  markets?: Array<{
    id: string;
    title: string;
    status: MarketStatus;
    opensAt: string;
    closesAt: string;
  }>;
}

export interface ResolutionCandidate {
  id: string;
  marketId: string;
  eventTitle: string;
  marketTitle: string;
  /** Human-readable legacy hint. The authoritative selection is the outcome ID below. */
  proposedOutcome: string;
  proposedWinningOutcomeId?: string | null;
  sourceName: string;
  sourceUrl: string;
  sourceTimestamp: string;
  evidenceHash: string;
  proposedBy: string;
  proposedAt: string;
  exposureAtoms: number;
  exposureVusd: number;
  holdersCount: number;
  payoutAtoms: number;
  payoutVusd: number;
  rules?: string;
  note: string;
  checklist: Array<{ label: string; passed: boolean }>;
  outcomes?: Array<{
    id: string;
    slug: string;
    title: string;
    sortOrder?: number;
  }>;
}

export interface OrderBookLevel {
  price: number;
  quantity: number;
  total: number;
}

export interface FillSummary {
  id: string;
  time: string;
  outcomeId?: string;
  outcomeTitle?: string;
  outcome: string;
  price: number;
  quantity: number;
  maker: string;
  taker: string;
}

export interface MarketMonitor {
  market: MarketSummary;
  sequence: number;
  collateralAtoms: number;
  collateralVusd: number;
  mintedPairs: number;
  spread: number;
  yesBids: OrderBookLevel[];
  yesAsks: OrderBookLevel[];
  books?: Array<{
    outcomeId: string;
    slug: string;
    title: string;
    sortOrder: number;
    bestBidAtoms?: number | null;
    bestAskAtoms?: number | null;
    bids: OrderBookLevel[];
    asks: OrderBookLevel[];
  }>;
  volumePoints: number[];
  probabilityPoints: number[];
  fills: FillSummary[];
  mm: {
    runtimeEnabled: boolean;
    enabled: boolean;
    strategy: string;
    fairValue: number;
    targetSpread: number;
    orderSize: number;
    maxInventory: number;
    currentYesInventory: number;
    currentNoInventory: number;
    inventories?: Array<{
      outcomeId: string;
      title: string;
      sortOrder: number;
      quantity: number;
      reservedQuantity: number;
    }>;
    treasuryLimitAtoms: number;
    treasuryLimitVusd: number;
    treasuryUsedAtoms: number;
    treasuryUsedVusd: number;
    lastHeartbeat: string;
    systemAccountId?: string;
    killSwitch?: boolean;
    spreadAtoms?: number;
    levels?: number;
    levelSpacingAtoms?: number;
    quoteSize?: number;
    maxCashBudgetAtoms?: number;
    maxInventoryPerOutcome?: number;
  };
  eligibleSystemAccounts?: Array<{
    id: string;
    name: string;
    availableAtoms: number;
    reservedAtoms: number;
  }>;
}

export interface CategoryOption {
  id: string;
  slug: string;
  title: string;
}

export interface CreateEventInput {
  categoryId: string;
  slug: string;
  title: string;
  description: string | null;
  imageUrl: string | null;
  startsAt: string | null;
}

export interface CreateMarketInput {
  eventId: string;
  slug: string;
  title: string;
  rules: string;
  template: "ManualBinary" | "PriceDirection" | "MutuallyExclusive";
  opensAt: string;
  closesAt: string;
  outcomes: Array<{
    slug: string;
    title: string;
    initialProbabilityBps: number;
    sortOrder: number;
  }>;
  sourceSymbol: string | null;
  sourceInterval: string | null;
}

export type MarketLifecycleAction = "schedule" | "open" | "suspend" | "resume" | "close";

export interface AdminActionInput {
  reason: string;
}

export interface ResolutionPreviewInput {
  winningOutcomeId: string | null;
  void: boolean;
  evidenceJson: string;
  sourceUrl: string | null;
}

export interface ResolutionPreviewResult {
  id: string;
  status: string;
  payouts: Array<{ outcomeId: string; payoutAtoms: number }>;
}

export interface MarketMakerConfigInput {
  systemAccountId: string;
  enabled: boolean;
  spreadAtoms: number;
  levels: number;
  levelSpacingAtoms: number;
  quoteSize: number;
  maxCashBudgetAtoms: number;
  maxInventoryPerOutcome: number;
}

export interface MarketMakerResponse {
  config: {
    systemAccountId: string;
    enabled: boolean;
    killSwitch: boolean;
    spreadAtoms: number;
    levels: number;
    levelSpacingAtoms: number;
    quoteSize: number;
    maxCashBudgetAtoms: number;
    maxInventoryPerOutcome: number;
  };
  state: {
    lastRefreshAt: string | null;
    lastError: string | null;
    consecutiveErrors: number;
  } | null;
}

export interface UserSummary {
  id: string;
  displayName: string;
  email: string;
  initials: string;
  status: "active" | "review" | "blocked";
  balanceAtoms: number;
  balanceVusd: number;
  reservedAtoms: number;
  reservedVusd: number;
  openOrders: number;
  markets: number;
  joinedAt: string;
  flag?: string;
}

export interface JobSummary {
  id: string;
  name: string;
  group: string;
  status: "healthy" | "warning" | "failed" | "paused";
  cadence: string;
  lastRunAt: string;
  durationMs: number;
  nextRunAt: string;
  processed: number;
  failed: number;
}

export interface AuditEntry {
  id: string;
  at: string;
  actor: string;
  actorType: "admin" | "system" | "mm";
  action: string;
  entity: string;
  entityId: string;
  requestId: string;
  ip: string;
  result: "success" | "pending" | "retrying" | "dead_letter";
  detail: string;
}

export interface DashboardData {
  metrics: Metric[];
  queues: QueueSummary[];
  liveMarkets: MarketSummary[];
  resolutions: ResolutionCandidate[];
  jobs: JobSummary[];
  platform: {
    status: "operational" | "degraded";
    ledgerDriftAtoms: number;
    ledgerDriftVusd: number;
    outboxLagSeconds: number;
    outboxDeadLetters: number;
    matchingP95Ms: number;
    activeConnections: number;
  };
}

export interface AdminApi {
  getDashboard(): Promise<DashboardData>;
  getEvents(): Promise<EventSummary[]>;
  getMarket(id: string): Promise<MarketMonitor>;
  getResolutions(): Promise<ResolutionCandidate[]>;
  getUsers(): Promise<UserSummary[]>;
  getJobs(): Promise<JobSummary[]>;
  getAudit(): Promise<AuditEntry[]>;
}
