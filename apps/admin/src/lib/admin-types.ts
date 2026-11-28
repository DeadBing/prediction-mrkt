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
  eventId?: string;
  eventSlug?: string;
  eventTitle: string;
  title: string;
  category: string;
  categorySlug?: string;
  template?: string;
  sourceProvider?: string | null;
  sourceSymbol?: string | null;
  sourceInterval?: string | null;
  strikePrice?: number | null;
  opensAt?: string | null;
  expectedResolutionAt?: string | null;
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

export interface EventMarketSummary {
  id: string;
  title: string;
  template: string;
  sourceProvider: string | null;
  sourceSymbol: string | null;
  sourceInterval: string | null;
  strikePrice?: number | null;
  status: MarketStatus;
  opensAt: string;
  closesAt: string;
  openOrders: number;
  uniqueParticipants: number;
  fillCount: number;
  traderCount: number;
  volumeAtoms: number;
  volumeVusd: number;
}

/** How the markets of one event relate: a plain container, unrelated questions, or one winner among many. */
export type MarketGrouping = "None" | "Independent" | "MutuallyExclusive";

export interface EventSummary {
  id: string;
  slug?: string;
  title: string;
  grouping?: MarketGrouping;
  seriesKey?: string | null;
  category: string;
  categorySlug?: string;
  status: EventStatus;
  marketsCount: number;
  liveMarketsCount: number;
  volumeAtoms: number;
  volumeVusd: number;
  startsAt: string;
  owner: string;
  markets?: EventMarketSummary[];
}

export interface ResolutionCandidate {
  id: string;
  marketId: string;
  eventTitle: string;
  marketTitle: string;
  template?: string | null;
  sourceProvider?: string | null;
  sourceSymbol?: string | null;
  sourceInterval?: string | null;
  strikePrice?: number | null;
  /** Human-readable legacy hint. The authoritative selection is the outcome ID below. */
  proposedOutcome: string;
  proposedWinningOutcomeId?: string | null;
  proposedPayouts?: Array<{ outcomeId: string; payoutAtoms: number }>;
  proposedByAdminId?: string | null;
  proposalRevision?: number;
  lastRejection?: { id: string; revision: number; reason: string; rejectedAt: string } | null;
  evidenceJson?: string | null;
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

export type DisputeStatus = "PendingReview" | "Accepted" | "Rejected" | "Resolved";
export type DisputeBondStatus = "Reserved" | "Released" | "Forfeited" | "AwaitingDeposit";
export type DisputeDecisionKind = "Accept" | "Reject";

export interface AdminDispute {
  id: string;
  eventId: string;
  marketId: string;
  resolutionId: string;
  submittedByUserId: string;
  accountId: string;
  clientRequestId: string;
  status: DisputeStatus;
  reason: string;
  bondAtoms: number;
  bondStatus: DisputeBondStatus;
  eligibleQuantityAtClose: number;
  exposureAtomsAtClose: number;
  eligibilitySnapshotJson: string;
  submittedAt: string;
  challengeEndsAt: string;
  incidentId: string | null;
  decision: {
    kind: DisputeDecisionKind;
    adminUserId?: string;
    reason: string;
    createdAt: string;
  } | null;
  resolvedByResolutionId: string | null;
  resolvedAt: string | null;
}

export interface ResolutionIncidentSummary {
  id: string;
  marketId: string;
  baselineResolutionId: string;
  trigger: "AcceptedDispute" | "ProviderCorrection" | "Manual";
  triggerDisputeId: string | null;
  observedReferenceCandleId: string | null;
  summary: string;
  status: "Open" | "Resolved";
  openedByUserId: string | null;
  openedAt: string;
  resolvedByResolutionId: string | null;
  resolvedAt: string | null;
}

export interface ResolutionCorrectionSummary {
  id: string;
  marketId: string;
  baselineResolutionId: string;
  supersedesCorrectionId: string | null;
  incidentId: string;
  revisionNumber: number;
  kind: "Correction" | "Reaffirmation";
  method: "Manual" | "Void";
  winningOutcomeId: string | null;
  status: "Proposed" | "Confirmed" | "Rejected";
  proposedByUserId: string;
  confirmedByUserId: string | null;
  rejectedByUserId: string | null;
  reason: string;
  evidenceJson: string;
  sourceUrl: string | null;
  proposedAt: string;
  confirmedAt: string | null;
  rejectedAt: string | null;
  appliedAt: string | null;
  compensationAtoms: number;
  compensatedAt: string | null;
  payouts: Array<{ outcomeId: string; payoutAtoms: number }>;
}

export interface ResolutionCorrectionResult {
  id: string;
  marketId: string;
  revisionNumber: number;
  kind: "Correction" | "Reaffirmation";
  status: "Proposed" | "Confirmed" | "Rejected";
  winningOutcomeId: string | null;
  payouts: Array<{ outcomeId: string; payoutAtoms: number }>;
  proposedAt: string;
  confirmedAt: string | null;
  compensationAtoms: number;
  compensatedAt: string | null;
}

export interface ResolutionCorrectionPreviewInput {
  incidentId: string;
  winningOutcomeId: string | null;
  void: boolean;
  reason: string;
  evidenceJson: string;
  sourceUrl: string | null;
}

export interface DisputeDecisionResult {
  id: string;
  eventId: string;
  marketId: string;
  resolutionId: string;
  status: DisputeStatus;
  bondAtoms: number;
  bondStatus: DisputeBondStatus;
  submittedAt: string;
  challengeEndsAt: string;
  resolvedByResolutionId: string | null;
  resolvedAt: string | null;
}

export interface OrderBookLevel {
  price: number;
  quantity: number;
  total: number;
}

export interface AdminUserIdentity {
  id: string;
  displayName: string;
  handle: string;
  email: string;
}

export interface AdminMarketActor {
  accountId: string | null;
  accountKind: string;
  accountName: string | null;
  user: AdminUserIdentity | null;
}

export interface AdminOpenOrder {
  id: string;
  outcomeId: string;
  outcomeTitle: string;
  side: string;
  source: string;
  timeInForce: string;
  status: string;
  limitPriceAtoms: number;
  priceAtoms: number;
  price: number;
  quantity: number;
  filledQuantity: number;
  remainingQuantity: number;
  createdAt: string;
  accountId: string | null;
  accountKind: string;
  accountName: string | null;
  user: AdminUserIdentity | null;
}

export interface FillSummary {
  buyerFeeAtoms: number;
  sellerFeeAtoms: number;
  makerFeeAtoms: number;
  takerFeeAtoms: number;
  makerFeeRate: number;
  takerFeeRate: number;
  feeProfileId: string | null;
  feeProfileRevision: number;
  id: string;
  time: string;
  outcomeId?: string;
  outcomeTitle?: string;
  outcome: string;
  priceAtoms: number;
  price: number;
  quantity: number;
  kind: string;
  executionGroupId: string;
  matchSequence: number;
  executionIndex: number;
  maker: string;
  taker: string;
  makerActor: AdminMarketActor | null;
  takerActor: AdminMarketActor | null;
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
  openOrdersTotal: number;
  openOrdersPage?: number;
  openOrdersPageSize?: number;
  openOrdersHasMore: boolean;
  openOrderHumanParticipantsTotal?: number;
  openOrders: AdminOpenOrder[];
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
  template: "ManualBinary" | "PriceDirection" | "MutuallyExclusive" | "EconomicRelease" | "NaturalEarthquake" | "NaturalWeather" | "FootballMatch";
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
  clientRequestId?: string;
  expectedRejectedProposalId?: string | null;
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
  reason?: string;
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
  fairValueValidUntil: string | null;
  runtimeEnabled: boolean;
  refreshSeconds: number;
  activeQuotes: number;
  reservedQuoteAtoms: number;
  inventories: NonNullable<MarketMonitor["mm"]["inventories"]>;
  acceptsOrders: boolean;
  observedAt: string;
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

export interface MarketMakerRefreshResult {
  marketId: string;
  refreshed: boolean;
  halted: boolean;
  quotesPlaced: number;
  quotesCancelled: number;
  error: string | null;
}

export interface MarketMakerFairValue {
  source: string;
  observedAt: string;
  validUntil: string;
  probabilitiesBps: Record<string, number>;
}

export interface MarketMakerCapitalRequest extends Omit<MarketMakerConfigInput, "systemAccountId" | "enabled"> {
  fairValue?: MarketMakerFairValue | null;
  automaticModel?: string | null;
  valuationId?: string | null;
  replacesProposalId?: string | null;
  id: string;
  capitalAtoms: number;
  maxLossAtoms: number;
  completeSets: number;
  reason: string;
}

export interface MarketMakerValuationPreview {
  available: boolean;
  error: string | null;
  valuation: MarketMakerValuationView | null;
}

export interface MarketMakerValuationView {
    id: string; marketId: string; model: string; bindingHash: string; inputHash: string;
    evidenceJson: string; fairValue: MarketMakerFairValue; createdAt: string;
}

export interface MarketMakerCapitalProposal {
  id: string;
  proposedBy: string;
  confirmedBy: string | null;
  expectedRevision: number;
  createdAt: string;
  confirmedAt: string | null;
  cancelledAt: string | null;
  request: MarketMakerCapitalRequest;
}

export interface MarketMakerCapitalSnapshot {
  runtimeEnabled: boolean;
  pilotMaxLossAtoms: number;
  pilotUsedRiskAtoms: number;
  pendingProposal: MarketMakerCapitalProposal | null;
  capital: {
    accountId: string;
    fundedAtoms: number;
    maxLossAtoms: number;
    reservedRiskAtoms: number;
    revision: number;
    approvedProposalId: string;
    fairValue: MarketMakerFairValue | null;
    valuation: MarketMakerValuationView | null;
    availableAtoms: number;
    reservedAtoms: number;
    returnedAtoms: number;
    finalLossAtoms: number;
    returnedAt: string | null;
    risk: { worstLossAtoms: number; outcomes: Array<{ outcomeId: string; terminalAtoms: number; profitLossAtoms: number }> };
  } | null;
}

export interface UserSummary {
  id: string;
  role: "User" | "Admin";
  passwordLoginEnabled: boolean;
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
  status: "healthy" | "warning" | "failed" | "paused" | "disabled" | "idle" | "stale" | "error";
  cadence: string;
  lastRunAt: string | null;
  durationMs: number;
  nextRunAt: string | null;
  processed: number;
  failed: number;
}

/** Lifecycle of one automated natural occurrence, as reported by `GET /admin/natural/*`. */
export type NaturalOccurrenceStatus = "MarketsCreated" | "AwaitingObservation" | "Stalled" | "Resolved";
export type NaturalThresholdSource = "History" | "LastKnownGood" | "Default";
export type NaturalProbabilitySource = "Ensemble" | "Fallback";
/** Why a published probability is a fallback. A stable code, so the console localises it instead of provider prose. */
export type NaturalFallbackReason = "None" | "EnsembleUnavailable" | "EnsembleInsufficientMembers";

/**
 * One country-month earthquake occurrence. Both markets of the occurrence live in this row, so the thresholds,
 * probabilities and results come in magnitude/count pairs. Probabilities stay in basis points as the wire reports
 * them; the conversion to a percentage happens where the value is formatted.
 */
export interface NaturalEarthquakeOccurrence {
  id: string;
  provider: string;
  countryCode: string;
  periodStart: string;
  periodEnd: string;
  calculatedMagnitude: number;
  calculatedCount: number;
  minimumMagnitude: number;
  magnitudeRawProbabilityBps: number;
  magnitudeBaseProbabilityBps: number;
  countRawProbabilityBps: number;
  countBaseProbabilityBps: number;
  magnitudeThresholdSource: NaturalThresholdSource;
  countThresholdSource: NaturalThresholdSource;
  historyStart: string;
  historyEnd: string;
  historyMonths: number;
  geoVersion: string;
  status: NaturalOccurrenceStatus;
  predictionEventId: string | null;
  /** The Yes answer is already determined. It is not a settlement: the full period is re-read at resolution. */
  magnitudeConditionMetAt: string | null;
  magnitudeTriggerEventId: string | null;
  countConditionMetAt: string | null;
  observedMaximumMagnitude: number | null;
  observedCount: number | null;
  observedAt: string | null;
  magnitudeResult: boolean | null;
  countResult: boolean | null;
  sourceUrl: string | null;
  verificationSourceUrl: string | null;
  marketsCreatedAt: string | null;
  resolvedAt: string | null;
  attempts: number;
  lastAttemptAt: string | null;
  nextAttemptAt: string | null;
  lastError: string | null;
}

/** One provider time window that has been read into the earthquake catalogue. */
export interface NaturalEarthquakeIngestionEntry {
  provider: string;
  windowStart: string;
  windowEnd: string;
  geoVersion: string;
  minimumMagnitude: number;
  eventsStored: number;
  completedAt: string | null;
  lastSuccessAt: string | null;
  attempts: number;
  nextAttemptAt: string | null;
  lastError: string | null;
}

export interface NaturalEarthquakeDashboard {
  occurrences: NaturalEarthquakeOccurrence[];
  ingestion: NaturalEarthquakeIngestionEntry[];
  observationCount: number;
}

/** One city-day temperature occurrence, carrying the maximum and minimum markets of that day. */
export interface NaturalWeatherOccurrence {
  id: string;
  provider: string;
  cityCode: string;
  /** A local calendar day such as `2026-08-05`, never an instant. */
  targetDate: string;
  timeZoneId: string;
  localDayStart: string;
  localDayEnd: string;
  latitude: number;
  longitude: number;
  elevation: number;
  cellSelection: string;
  temperatureUnit: string;
  ensembleModel: string;
  forecastMaximumCelsius: number;
  forecastMinimumCelsius: number;
  maximumThresholdCelsius: number;
  minimumThresholdCelsius: number;
  maximumRawProbabilityBps: number;
  maximumBaseProbabilityBps: number;
  minimumRawProbabilityBps: number;
  minimumBaseProbabilityBps: number;
  probabilitySource: NaturalProbabilitySource;
  /** `None` whenever the probability came from the ensemble. */
  fallbackReason: NaturalFallbackReason;
  /** The provider diagnostic behind the code: English prose, shown as diagnostic detail and never translated. */
  fallbackDetail: string | null;
  ensembleMembers: number;
  status: NaturalOccurrenceStatus;
  predictionEventId: string | null;
  /** The unrounded settlement readings. Rounding belongs to threshold creation only. */
  actualMaximumCelsius: number | null;
  actualMinimumCelsius: number | null;
  actualObservedAt: string | null;
  maximumResult: boolean | null;
  minimumResult: boolean | null;
  forecastSourceUrl: string | null;
  ensembleSourceUrl: string | null;
  settlementSourceUrl: string | null;
  verificationSourceUrl: string | null;
  marketsCreatedAt: string | null;
  resolvedAt: string | null;
  attempts: number;
  lastAttemptAt: string | null;
  nextAttemptAt: string | null;
  lastError: string | null;
}

export interface NaturalWeatherDashboard {
  occurrences: NaturalWeatherOccurrence[];
}

export interface NaturalCountryConfig {
  id: string;
  code: string;
  nameEn: string;
  nameRu: string;
  isActive: boolean;
  sortOrder: number;
  updatedAt: string;
}

export interface NaturalCityConfig {
  id: string;
  code: string;
  cityNameEn: string;
  cityNameRu: string;
  countryNameEn: string;
  countryNameRu: string;
  countryCode: string;
  openMeteoLocationId: number | null;
  latitude: number;
  longitude: number;
  elevation: number;
  timeZoneId: string;
  isActive: boolean;
  sortOrder: number;
  updatedAt: string;
}

export interface NaturalConfig {
  geoVersion: string;
  countries: NaturalCountryConfig[];
  cities: NaturalCityConfig[];
}

export interface NaturalActivationInput {
  isActive: boolean;
  reason: string;
}

export interface NaturalActivationResult {
  code: string;
  isActive: boolean;
}

export interface AuditEntry {
  id: string;
  at: string;
  actor: string;
  actorType: "admin" | "client" | "system" | "mm";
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

export type WhiteLabelStatus = "Draft" | "Active" | "Suspended";
export type WhiteLabelMode = "Dark" | "Light";

/** The stored palette, in the same order as `ColorPalette.TokenNames` on the backend. */
export interface WhiteLabelPalette {
  background: string;
  backgroundSoft: string;
  surface: string;
  surfaceRaised: string;
  border: string;
  textPrimary: string;
  textMuted: string;
  accent: string;
  accentHover: string;
  accentContrast: string;
  positive: string;
  negative: string;
  warning: string;
  info: string;
}

export interface WhiteLabelColorSchemeSummary {
  id: string;
  mode: WhiteLabelMode;
  name: string;
  palette: WhiteLabelPalette;
  extraTokens: Record<string, string> | null;
  cssUrl: string;
  createdAt: string;
  updatedAt: string;
}

export interface WhiteLabelSummary {
  id: string;
  slug: string;
  name: string;
  host: string | null;
  status: WhiteLabelStatus;
  isDefault: boolean;
  defaultLocale: string;
  logoUrl: string | null;
  logoDarkUrl: string | null;
  faviconUrl: string | null;
  supportEmail: string | null;
  /** When an operator switched the brand off the site (UTC ISO-8601), or null while it is shown. Independent of `status`. */
  disabledAt: string | null;
  /** Null for a tenant an operator created; set for a brand built in the public constructor. */
  ownerUserId: string | null;
  ownerHandle: string | null;
  ownerDisplayName: string | null;
  previewPath: string;
  colorSchemes: WhiteLabelColorSchemeSummary[];
  createdAt: string;
  updatedAt: string;
}

/** Bounded, not paginated: `total` is the real row count so a cut list is visible as one. */
export interface WhiteLabelCatalog {
  total: number;
  limit: number;
  items: WhiteLabelSummary[];
}

/** `PUT /api/admin/whitelabels/{id}` is a full replacement, so host and status travel even when unchanged. */
export interface WhiteLabelUpdateInput {
  name: string;
  host: string | null;
  status: WhiteLabelStatus;
  defaultLocale: string;
  logoUrl: string | null;
  logoDarkUrl: string | null;
  faviconUrl: string | null;
  supportEmail: string | null;
}

/** `POST /api/admin/whitelabels/{id}/colorschemes` upserts the palette of one mode. */
export interface WhiteLabelColorSchemeInput {
  mode: WhiteLabelMode;
  name: string;
  palette: WhiteLabelPalette;
  extraTokens: Record<string, string> | null;
}

export type WhiteLabelAsset = "logo" | "logo-dark" | "favicon";

/** Response of `POST /api/admin/whitelabels/{id}/enable|disable`. */
export interface WhiteLabelVisibilityResult {
  id: string;
  disabledAt: string | null;
}

export type FootballMatchStatus = "Discovered" | "MarketsCreated" | "AwaitingScore" | "Stalled" | "Resolved";
export type FootballListOptions = { status?: FootballMatchStatus; limit?: number; offset?: number; protocolQueue?: boolean; awaitingConfirmation?: boolean };
export type FootballMatchWinner = "Home" | "Draw" | "Away";
export type FootballProbabilitySource = "ConsensusOdds" | "Fallback";

export interface FootballOddsLeague {
  id: string;
  sportKey: string;
  titleEn: string;
  titleRu: string;
  isActive: boolean;
  sortOrder: number;
}

export interface FootballOddsSyncEntry {
  provider: string;
  lastRunAt: string | null;
  lastSuccessAt: string | null;
  nextEligibleAt: string | null;
  lastCreditsRemaining: number | null;
  attempts: number;
  lastError: string | null;
  updatedAt: string;
}

export interface FootballOddsCredits {
  timestamp: string;
  creditsRemaining: number | null;
  creditsUsedTotal: number | null;
  requestType: string;
  success: boolean;
}

export interface FootballOddsMatchMarket {
  marketId: string;
  variant: FootballMatchWinner;
  slug: string;
  title: string;
  status: string;
  closesAt: string;
  tradingClosesAt: string | null;
  expectedResolutionAt: string | null;
  resolutionId: string | null;
}

export interface FootballOddsMatch {
  awaitingConfirmation?: boolean;
  id: string;
  provider: string;
  externalEventId: string;
  sport: string;
  sportKey: string;
  leagueTitle: string;
  homeTeam: string;
  awayTeam: string;
  commenceTime: string;
  status: FootballMatchStatus;
  result: FootballMatchWinner | null;
  homeScore: number | null;
  awayScore: number | null;
  probabilitySource: FootballProbabilitySource | null;
  skipReason: string | null;
  providerDriftNote: string | null;
  predictionEventId: string | null;
  sourceUrl: string | null;
  verificationSourceUrl: string | null;
  marketsCreatedAt: string | null;
  scoreObservedAt: string | null;
  resolvedAt: string | null;
  attempts: number;
  nextAttemptAt: string | null;
  lastError: string | null;
  createdAt: string;
  updatedAt: string;
  markets: FootballOddsMatchMarket[];
}

export interface FootballOddsDashboard {
  queueTotal?: number | null;
  leagues: FootballOddsLeague[];
  sync: FootballOddsSyncEntry[];
  credits: FootballOddsCredits | null;
  matches: FootballOddsMatch[];
}

export interface GroupReviewView {
  family: "earthquake" | "economic";
  canPropose: boolean;
  incidentId: string | null;
  proposal: { id: string; proposedBy: string; proposedAt: string; confirmedBy: string | null; confirmedAt: string | null;
    reason: string; sourceUrl: string; factsJson: string } | null;
}

export interface FootballProtocolView {
  matchId: string; homeTeam: string; awayTeam: string; commenceTime: string; canPropose: boolean; reviewsPriorResult: boolean;
  proposalId: string | null; homeScore: number | null; awayScore: number | null;
  sourceUrl: string | null; proposedBy: string | null; confirmedBy: string | null;
  incidentId?: string | null; previousProtocolId?: string | null;
}

export interface AdminApi {
  getTradingPilot(): Promise<import("./trading-pilot").TradingPilotSnapshot>;
  getGroupReview(marketId: string): Promise<GroupReviewView | null>;
  getFootballProtocol(marketId: string): Promise<FootballProtocolView | null>;
  getAutomaticMarketMaking(): Promise<import("./automatic-market-making").AutomaticSnapshot>;
  getTradingFees(): Promise<import("./trading-fees").TradingFeeSnapshot>;
  getMarketMaking(): Promise<import("./market-making").MarketMakingSnapshot>;
  getDashboard(): Promise<DashboardData>;
  getWhiteLabels(): Promise<WhiteLabelCatalog>;
  getWhiteLabel(id: string): Promise<WhiteLabelSummary | null>;
  getEvents(options?: { type?: string }): Promise<EventSummary[]>;
  getEvent(id: string): Promise<EventSummary | null>;
  getMarket(id: string, options?: { openOrdersPage?: number; openOrdersPageSize?: number }): Promise<MarketMonitor>;
  getResolutions(): Promise<ResolutionCandidate[]>;
  getDisputes(): Promise<AdminDispute[]>;
  getResolutionIncidents(): Promise<ResolutionIncidentSummary[]>;
  getResolutionCorrections(): Promise<ResolutionCorrectionSummary[]>;
  getJobs(): Promise<JobSummary[]>;
  getNaturalEarthquakes(options?: { status?: NaturalOccurrenceStatus; limit?: number }): Promise<NaturalEarthquakeDashboard>;
  getNaturalWeather(options?: { status?: NaturalOccurrenceStatus; limit?: number }): Promise<NaturalWeatherDashboard>;
  getNaturalConfig(): Promise<NaturalConfig>;
  getFootballOdds(options?: FootballListOptions): Promise<FootballOddsDashboard>;
  getAudit(): Promise<AuditEntry[]>;
}
