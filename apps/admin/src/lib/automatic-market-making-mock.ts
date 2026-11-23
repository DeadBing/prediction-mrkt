import { automaticErrorMessages, automaticProfile, resolveAutomaticOptions, type AutomaticFundingRequest, type AutomaticHistoryPage, type AutomaticLossStopResetRequest, type AutomaticMarket, type AutomaticSettingsRequest, type AutomaticSnapshot, type AutomaticTradingOptions } from "./automatic-market-making.ts";

const fundingOperations = new WeakMap<AutomaticSnapshot, Map<string, string>>();
function carryFunding(source: AutomaticSnapshot, result: AutomaticSnapshot): AutomaticSnapshot {
  fundingOperations.set(result, fundingOperations.get(source) ?? new Map());
  return result;
}

export function createMockAutomaticSnapshot(now = new Date().toISOString()): AutomaticSnapshot {
  const defaults: AutomaticTradingOptions = {
    tradingMode: "ClassicMm", automaticEnabled: false, p2pEnabled: true, feeEnabled: true, tradingFeeRate: 0.02,
    minimumOrderAtoms: 100, maximumOrderAtoms: 10_000_000, priceTickAtoms: 100, lmsrB: 200,
    initialYesPriceAtoms: 5_000, minimumPriceAtoms: 100, maximumPriceAtoms: 9_900,
    maxMmFillPerOrderAtoms: 1_000_000, maxMmExposurePerUserAtoms: 10_000_000, userExposureWindowSeconds: 86_400,
    capitalAtoms: 5_000_000, globalRiskLimitAtoms: 2_000_000, categoryRiskLimitAtoms: 2_000_000, eventRiskLimitAtoms: 5_000_000,
    dailyVolumeLimitAtoms: 10_000_000, monthlyVolumeLimitAtoms: 100_000_000, dailyStopLossAtoms: 300_000, monthlyStopLossAtoms: 1_000_000,
    autoMmActivation: true, autoMmDeactivation: true, riskReductionPriority: true, partialFill: true, keepUnfilledOrders: true,
    guaranteedLossProtection: true, autoSwitching: true, p2pStandbyThreshold: 0.9, p2pReactivationThreshold: 0.6,
    evaluationWindowSeconds: 900, minimumOrdersForEvaluation: 20, minimumP2pDepth: 20, maximumSpreadAtoms: 500, automaticReentry: true,
  };
  const categories = [
    { slug: "crypto", title: "Криптовалюты" }, { slug: "forex", title: "Forex и сырьевые товары" },
    { slug: "economics", title: "Экономика" }, { slug: "natural", title: "Природа" }, { slug: "sports", title: "Спорт" },
  ].map((category, index) => ({ ...category, id: `b0000000-0000-4000-8000-${String(index + 1).padStart(12, "0")}` }));
  const titles = ["BTC/USDT · текущий час", "EUR/USD · текущий час", "Инфляция США · следующий релиз", "Температура в Токио · завтра", "Футбол · победа хозяев"];
  const markets: AutomaticMarket[] = categories.map((category, index) => ({
    marketId: `a0000000-0000-4000-8000-${String(index + 1).padStart(12, "0")}`,
    eventId: `e0000000-0000-4000-8000-${String(index + 1).padStart(12, "0")}`, categoryId: category.id,
    title: titles[index], lifecycleStatus: "Open", status: "Active", tradingMode: "ClassicMm", mmStatus: "Disabled", effective: { ...defaults },
    currentRiskAtoms: 0, reservedCapitalAtoms: 0, availableCapitalAtoms: 0, dailyVolumeAtoms: 0, monthlyVolumeAtoms: 0,
    mmVolumeAtoms: 0, p2pVolumeAtoms: 0, p2pFillRate: 0, feesEarnedAtoms: 0, realizedPnlAtoms: 0, worstCaseCompanyPnlAtoms: 0, otherCostsAtoms: 0, netCompanyPnlAtoms: 0,
    yesPriceAtoms: 5_000, noPriceAtoms: 5_000, yesContracts: 0, noContracts: 0, resultYesAtoms: 0, resultNoAtoms: 0, blockers: [],
    fundedCapitalAtoms: 0, hasOpenMmPositions: false,
  }));
  return recalculate({ revision: 0, runtimeEnabled: true, canManage: true, defaults, profiles: [], categories, markets, updatedAt: now, lossStops: [],
    centralCeilings: { capitalAtoms: 5_000_000, globalRiskLimitAtoms: 2_000_000, eventRiskLimitAtoms: 500_000, dailyVolumeLimitAtoms: 10_000_000, monthlyVolumeLimitAtoms: 100_000_000, maxOrderSizeAtoms: 100_000, dailyStopLossAtoms: 300_000, monthlyStopLossAtoms: 1_000_000 } });
}
function recalculate(snapshot: AutomaticSnapshot): AutomaticSnapshot {
  return { ...snapshot,
    profiles: snapshot.profiles.map(profile => ({ ...profile, effective: resolveAutomaticOptions(snapshot, profile.scope, profile.scopeId) })),
    markets: snapshot.markets.map(market => {
    const effective = resolveAutomaticOptions(snapshot, "Market", market.marketId);
    const automatic = effective.tradingMode === "Automatic" && effective.automaticEnabled;
    const blockers = automatic && market.fundedCapitalAtoms === 0 ? ["automatic_capital_required"] : [];
    if (automatic) for (const stop of snapshot.lossStops ?? []) {
      if (stop.scope === "Global" || stop.scope === "Category" && stop.scopeId === market.categoryId ||
          stop.scope === "Market" && stop.scopeId === market.marketId) blockers.push(stop.reason);
    }
    return { ...market, effective,
      netCompanyPnlAtoms: market.realizedPnlAtoms + market.feesEarnedAtoms - market.otherCostsAtoms,
      worstCaseCompanyPnlAtoms: Math.min(market.resultYesAtoms, market.resultNoAtoms) + market.feesEarnedAtoms - market.otherCostsAtoms,
      tradingMode: effective.tradingMode,
      mmStatus: automatic ? blockers.length ? "RiskLimited" : "Active" : "Disabled", blockers };
  }) };
}
export function applyMockAutomaticLossStopReset(snapshot: AutomaticSnapshot, request: AutomaticLossStopResetRequest): AutomaticSnapshot {
  if (!snapshot.canManage) throw new Error(automaticErrorMessages.automatic_super_admin_required);
  if (request.reason.trim().length < 5 || request.reason.trim().length > 1000)
    throw new Error(automaticErrorMessages.automatic_loss_stop_reset_invalid);
  const stops = snapshot.lossStops ?? [];
  const stop = stops.find(item => item.scope === request.scope && item.scopeId === request.scopeId);
  if (!stop || stop.stopId !== request.stopId) throw new Error(automaticErrorMessages.automatic_loss_stop_changed);
  return carryFunding(snapshot, recalculate({ ...snapshot, lossStops: stops.filter(item => item !== stop), updatedAt: new Date().toISOString() }));
}
export function applyMockAutomaticSettings(snapshot: AutomaticSnapshot, input: AutomaticSettingsRequest): AutomaticSnapshot {
  if (!snapshot.canManage) throw new Error(automaticErrorMessages.automatic_super_admin_required);
  if (snapshot.revision !== input.expectedRevision) throw new Error(automaticErrorMessages.automatic_settings_revision_conflict);
  const overrides = Object.fromEntries(Object.entries(input.overrides).filter(([, value]) => value != null));
  const profiles = snapshot.profiles.filter(profile => profile.scope !== input.scope || profile.scopeId !== input.scopeId);
  const next = { ...snapshot, revision: snapshot.revision + 1, profiles, updatedAt: new Date().toISOString() };
  const effective = resolveAutomaticOptions(next, input.scope, input.scopeId, overrides);
  if (effective.tradingMode === "Automatic" && effective.automaticEnabled && !input.confirmActivation) throw new Error(automaticErrorMessages.automatic_confirmation_required);
  const affected = snapshot.markets.filter(market => input.scope === "Global" || input.scope === "Category" && market.categoryId === input.scopeId || input.scope === "Market" && market.marketId === input.scopeId);
  profiles.push({ scope: input.scope, scopeId: input.scopeId, revision: next.revision, overrides, effective });
  if (input.scope !== "Global") {
    const global = automaticProfile(next, "Global", null);
    if (global) profiles[profiles.indexOf(global)] = { ...global, revision: next.revision };
    else profiles.push({ scope: "Global", scopeId: null, revision: next.revision, overrides: {}, effective: snapshot.defaults });
  }
  if (input.otherCostsAtoms != null) {
    if (input.scope !== "Market" || !Number.isSafeInteger(input.otherCostsAtoms) || input.otherCostsAtoms < 0 || input.otherCostsAtoms > 9e15)
      throw new Error(automaticErrorMessages.automatic_settings_invalid);
    next.markets = next.markets.map(market => market.marketId === input.scopeId ? { ...market, otherCostsAtoms: input.otherCostsAtoms! } : market);
  }
  const result = recalculate(next);
  for (const prior of affected) {
    const market = result.markets.find(item => item.marketId === prior.marketId)!;
    if (prior.hasOpenMmPositions && (market.effective.lmsrB !== prior.effective.lmsrB || market.effective.initialYesPriceAtoms !== prior.effective.initialYesPriceAtoms))
      throw new Error(automaticErrorMessages.automatic_lmsr_parameters_locked);
    if (market.tradingMode === "Automatic" && (prior.tradingMode !== "Automatic" || (!prior.effective.automaticEnabled && market.effective.automaticEnabled))) {
      if (!market.fundedCapitalAtoms) throw new Error(automaticErrorMessages.automatic_capital_required);
      if (market.currentRiskAtoms > market.reservedCapitalAtoms) throw new Error(automaticErrorMessages.automatic_capital_limit);
      validateAllocation(result, market, market.fundedCapitalAtoms, market.reservedCapitalAtoms);
    }
  }
  return carryFunding(snapshot, result);
}
function validateAllocation(snapshot: AutomaticSnapshot, market: AutomaticMarket, capitalAtoms: number, maxLossAtoms: number) {
  const global = resolveAutomaticOptions(snapshot, "Global", null);
  const category = resolveAutomaticOptions(snapshot, "Category", market.categoryId);
  const others = snapshot.markets.filter(item => item.marketId !== market.marketId);
  const categoryMarkets = others.filter(item => item.categoryId === market.categoryId);
  if (capitalAtoms > market.effective.capitalAtoms || others.reduce((sum, item) => sum + item.fundedCapitalAtoms, 0) + capitalAtoms > global.capitalAtoms || categoryMarkets.reduce((sum, item) => sum + item.fundedCapitalAtoms, 0) + capitalAtoms > category.capitalAtoms || others.reduce((sum, item) => sum + item.reservedCapitalAtoms, 0) + maxLossAtoms > global.globalRiskLimitAtoms || categoryMarkets.reduce((sum, item) => sum + item.reservedCapitalAtoms, 0) + maxLossAtoms > category.categoryRiskLimitAtoms || others.filter(item => item.eventId === market.eventId).reduce((sum, item) => sum + item.reservedCapitalAtoms, 0) + maxLossAtoms > market.effective.eventRiskLimitAtoms) throw new Error(automaticErrorMessages.automatic_capital_limit);
}

export function applyMockAutomaticFunding(snapshot: AutomaticSnapshot, marketId: string, input: AutomaticFundingRequest): AutomaticSnapshot {
  if (!snapshot.canManage) throw new Error(automaticErrorMessages.automatic_super_admin_required);
  const operations = fundingOperations.get(snapshot) ?? new Map<string, string>();
  const fingerprint = JSON.stringify({ marketId, capital: input.capitalAtoms, loss: input.maxLossAtoms, sets: input.completeSets, reason: input.reason.trim() });
  const prior = operations.get(input.operationId);
  if (prior) {
    if (prior !== fingerprint) throw new Error(automaticErrorMessages.automatic_funding_idempotency_conflict);
    return snapshot;
  }
  if (snapshot.revision !== input.expectedRevision) throw new Error(automaticErrorMessages.automatic_settings_revision_conflict);
  const market = snapshot.markets.find(item => item.marketId === marketId);
  if (!market) throw new Error(automaticErrorMessages.automatic_market_not_found);
  const delta = input.capitalAtoms - market.fundedCapitalAtoms;
  if (!snapshot.runtimeEnabled) throw new Error(automaticErrorMessages.automatic_runtime_disabled);
  if (market.tradingMode === "ClassicMm" && market.mmStatus === "Active") throw new Error("mm_capital_reservations_remain");
  if (market.status !== "Active") throw new Error(automaticErrorMessages.automatic_market_not_tradeable);
  if (![input.capitalAtoms, input.maxLossAtoms, input.completeSets].every(Number.isSafeInteger) || input.capitalAtoms <= 0 || input.maxLossAtoms < 0 || input.maxLossAtoms > input.capitalAtoms || input.maxLossAtoms < market.currentRiskAtoms || delta < 0 || input.completeSets < 0 || input.completeSets > 1_000_000 || input.completeSets * 10_000 > market.availableCapitalAtoms + delta) throw new Error(automaticErrorMessages.automatic_funding_invalid);
  validateAllocation(snapshot, market, input.capitalAtoms, input.maxLossAtoms);
  const result = recalculate({ ...snapshot, updatedAt: new Date().toISOString(), markets: snapshot.markets.map(item => item.marketId !== marketId ? item : { ...item, fundedCapitalAtoms: input.capitalAtoms, reservedCapitalAtoms: input.maxLossAtoms, availableCapitalAtoms: item.availableCapitalAtoms + delta - input.completeSets * 10_000, hasOpenMmPositions: item.hasOpenMmPositions || input.completeSets > 0 }) });
  operations.set(input.operationId, fingerprint); fundingOperations.set(result, operations);
  return result;
}
export function mockAutomaticHistory(offset = 0, limit = 50): AutomaticHistoryPage { return { items: [], total: 0, offset, limit }; }
