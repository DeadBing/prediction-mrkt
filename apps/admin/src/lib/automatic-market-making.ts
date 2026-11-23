import { automaticFields, type AutomaticField } from "./automatic-market-making-fields.ts";
import { mmAtomsToVusd, mmVusdToAtoms, type MmAtomLimits } from "./market-making.ts";

export type AutomaticTradingMode = "ClassicMm" | "P2POnly" | "Automatic";
export type AutomaticScope = "Global" | "Category" | "Market";
export interface AutomaticTradingOptions {
  tradingMode: AutomaticTradingMode; automaticEnabled: boolean; p2pEnabled: boolean; feeEnabled: boolean;
  tradingFeeRate: number; minimumOrderAtoms: number; maximumOrderAtoms: number; priceTickAtoms: number;
  lmsrB: number; initialYesPriceAtoms: number; minimumPriceAtoms: number; maximumPriceAtoms: number;
  maxMmFillPerOrderAtoms: number; maxMmExposurePerUserAtoms: number; userExposureWindowSeconds: number;
  capitalAtoms: number; globalRiskLimitAtoms: number; categoryRiskLimitAtoms: number; eventRiskLimitAtoms: number;
  dailyVolumeLimitAtoms: number; monthlyVolumeLimitAtoms: number; dailyStopLossAtoms: number; monthlyStopLossAtoms: number;
  autoMmActivation: boolean; autoMmDeactivation: boolean; riskReductionPriority: boolean; partialFill: boolean;
  keepUnfilledOrders: boolean; guaranteedLossProtection: boolean; autoSwitching: boolean;
  p2pStandbyThreshold: number; p2pReactivationThreshold: number; evaluationWindowSeconds: number;
  minimumOrdersForEvaluation: number; minimumP2pDepth: number; maximumSpreadAtoms: number; automaticReentry: boolean;
}
export type AutomaticOverrides = { [K in keyof AutomaticTradingOptions]?: AutomaticTradingOptions[K] | null };
export interface AutomaticProfile {
  scope: AutomaticScope; scopeId: string | null; revision: number; overrides: AutomaticOverrides; effective: AutomaticTradingOptions;
}
export interface AutomaticMarket {
  marketId: string; eventId: string; categoryId: string; title: string; lifecycleStatus: string; status: string;
  tradingMode: AutomaticTradingMode; mmStatus: string; effective: AutomaticTradingOptions;
  currentRiskAtoms: number; reservedCapitalAtoms: number; availableCapitalAtoms: number;
  dailyVolumeAtoms: number; monthlyVolumeAtoms: number; mmVolumeAtoms: number; p2pVolumeAtoms: number;
  p2pFillRate: number; feesEarnedAtoms: number; realizedPnlAtoms: number; worstCaseCompanyPnlAtoms: number; otherCostsAtoms: number; netCompanyPnlAtoms: number;
  yesPriceAtoms: number; noPriceAtoms: number; yesContracts: number; noContracts: number;
  resultYesAtoms: number; resultNoAtoms: number; blockers: string[];
  fundedCapitalAtoms: number; hasOpenMmPositions: boolean;
}
export interface AutomaticSnapshot {
  revision: number; runtimeEnabled: boolean; canManage: boolean; defaults: AutomaticTradingOptions;
  profiles: AutomaticProfile[]; categories: Array<{ id: string; slug: string; title: string; inheritedOverrides?: AutomaticOverrides | null }>;
  markets: AutomaticMarket[]; updatedAt: string; centralCeilings?: MmAtomLimits | null; lossStops?: AutomaticLossStop[];
}
export interface AutomaticLossStop {
  stopId: string; scope: AutomaticScope; scopeId: string | null; reason: string; triggeredAt: string;
}
export type AutomaticLossStopResetRequest = Omit<AutomaticLossStop, "triggeredAt">;
export interface AutomaticSettingsRequest {
  expectedRevision: number; scope: AutomaticScope; scopeId: string | null; overrides: AutomaticOverrides;
  confirmActivation: boolean; reason: string; otherCostsAtoms?: number;
}
export interface AutomaticFundingRequest {
  expectedRevision: number; operationId: string; capitalAtoms: number; maxLossAtoms: number; completeSets: number; reason: string;
}
export interface AutomaticHistoryItem {
  id: string; marketId: string; orderId: string; accountId: string; fillId: string | null; liquiditySource: string;
  outcomeId: string; side: string; quantity: number; priceAtoms: number; grossAtoms: number; feeAtoms: number;
  yesPriceBeforeAtoms: number | null; yesPriceAfterAtoms: number | null; riskBeforeAtoms: number | null; riskAfterAtoms: number | null;
  reason: string | null; mmStatus: string | null; createdAt: string; outcomeLabel: string; userId: string | null;
}
export interface AutomaticHistoryPage { items: AutomaticHistoryItem[]; total: number; offset: number; limit: number }
export type AutomaticDraft = Record<string, string>;

export const automaticModes: ReadonlyArray<{ value: AutomaticTradingMode; label: string }> = [
  { value: "ClassicMm", label: "Classic MM" }, { value: "P2POnly", label: "P2P Only" }, { value: "Automatic", label: "Automatic (Smart MM + P2P)" },
];
export const automaticStatusLabels: Record<string, string> = {
  Active: "Активен", Disabled: "Отключён", Paused: "Приостановлен", Standby: "Ожидание P2P",
  RiskLimited: "Ограничен риском", "Risk Limited": "Ограничен риском", ClassicMm: "Classic MM", P2POnly: "P2P Only", Automatic: "Automatic",
};
export const automaticErrorMessages: Record<string, string> = {
  automatic_category_disabled: "Automatic отключён в этой категории.",
  automatic_market_daily_stop_loss: "Достигнут дневной стоп-лосс Automatic на рынке.",
  automatic_market_monthly_stop_loss: "Достигнут месячный стоп-лосс Automatic на рынке.",
  automatic_loss_limit: "Исполнение превысило бы допустимый стоп-лосс Automatic.",
  automatic_loss_stop_reset_invalid: "Укажите область, срабатывание и причину сброса стоп-лосса.",
  automatic_loss_stop_changed: "Срабатывание стоп-лосса изменилось. Обновите данные.",
  automatic_loss_stop_limit_reached: "Дневной или месячный лимит этой области всё ещё достигнут.",
  automatic_category_daily_stop_loss: "Достигнут дневной стоп-лосс Automatic в категории.",
  automatic_category_monthly_stop_loss: "Достигнут месячный стоп-лосс Automatic в категории.",
  automatic_global_daily_stop_loss: "Достигнут глобальный дневной стоп-лосс Automatic.",
  automatic_global_monthly_stop_loss: "Достигнут глобальный месячный стоп-лосс Automatic.",
  automatic_activation_disabled: "Автоматическое подключение Smart MM отключено.",
  automatic_daily_stop_loss: "Достигнут дневной стоп-лосс Automatic.",
  automatic_monthly_stop_loss: "Достигнут месячный стоп-лосс Automatic.",
  automatic_full_fill_unavailable: "Полное исполнение заявки недоступно.",
  automatic_kill_switch: "Smart MM остановлен защитным выключателем.",
  automatic_limit_price: "Котировка Smart MM превышает лимитную цену заявки.",
  automatic_lmsr_calculation_failed: "Расчёт LMSR не прошёл проверку. Новые исполнения Smart MM остановлены.",
  automatic_lmsr_parameters_invalid: "Проверьте допустимые параметры LMSR.",
  automatic_outcome_binding_changed: "Исходы рынка изменились; новое исполнение Smart MM запрещено.",
  automatic_price_boundary: "Достигнута граница допустимой цены Smart MM.",
  automatic_risk_calculation_failed: "Расчёт риска не прошёл проверку. Новые исполнения Smart MM остановлены.",
  automatic_risk_limit: "Достигнут действующий риск-лимит Smart MM.",
  automatic_risk_reduction_priority: "Исполнение ограничено приоритетом снижения риска MM.",
  automatic_standby: "Smart MM ожидает; доступна пользовательская ликвидность.",
  automatic_unfilled: "Часть заявки осталась неисполненной.",
  automatic_volume_or_user_limit: "Достигнут лимит объёма MM или лимит пользователя.",
  automatic_activation_confirmation_required: "Подтвердите включение Automatic и выделенные риск-лимиты.",
  automatic_binary_market_required: "Automatic доступен только для бинарного рынка.",
  automatic_history_filter_invalid: "Проверьте фильтры истории исполнений Automatic.",
  automatic_lmsr_state_in_use: "Параметры LMSR нельзя менять при открытой экспозиции MM.",
  automatic_market_not_tradeable: "Торговое окно рынка закрыто; новые исполнения Smart MM недоступны.",
  automatic_positive_limits_required: "Для Automatic задайте положительные лимиты капитала, риска и стоп-лосса.",
  automatic_scope_not_found: "Категория или рынок настроек Automatic не найдены.",
  automatic_capital_limit: "Выделение капитала превышает действующий лимит капитала или риска Automatic.",
  automatic_funding_idempotency_conflict: "Эта операция выделения капитала уже использована с другими параметрами.",
  automatic_funding_invalid: "Проверьте общий капитал, лимит потерь, дополнительные полные наборы и причину.",
  automatic_mode_required: "Для выделения капитала выберите режим Automatic.",
  automatic_pending_capital_proposal: "У рынка есть неподтверждённое предложение капитала MM.",
  automatic_settings_revision_conflict: "Настройки Automatic изменены другим администратором. Обновите данные.",
  automatic_settings_invalid: "Проверьте параметры Automatic и их диапазоны.",
  automatic_confirmation_required: "Подтвердите включение Automatic и выделенные риск-лимиты.",
  automatic_runtime_disabled: "Automatic отключён конфигурацией запуска.",
  automatic_super_admin_required: "Изменять Automatic может только SUPER_ADMIN.",
  automatic_lmsr_parameters_locked: "Параметры LMSR нельзя менять при открытой экспозиции MM.",
  automatic_market_not_found: "Рынок для Automatic не найден.",
  automatic_capital_required: "Для исполнения Smart MM требуется выделенное обеспечение.",
  automatic_capital_insufficient: "Недостаточно свободного обеспечения Smart MM.",
  automatic_global_risk_limit: "Достигнут глобальный лимит риска Automatic.",
  automatic_category_risk_limit: "Достигнут лимит риска категории Automatic.",
  automatic_event_risk_limit: "Достигнут лимит риска события Automatic.",
  automatic_guaranteed_loss: "Исполнение заблокировано защитой от гарантированного убытка.",
  automatic_disabled: "Smart MM отключён в настройках.",
  automatic_unsupported_market: "Automatic доступен только для бинарного рынка.",
};

export function formatAutomaticAtoms(atoms: number, locale: "ru" | "en", suffix = true): string {
  return `${mmAtomsToVusd(atoms).toLocaleString(locale === "en" ? "en-US" : "ru-RU", { maximumFractionDigits: 4 })}${suffix ? " VUSD" : ""}`;
}
export function automaticFieldText(field: AutomaticField, value: AutomaticTradingOptions[keyof AutomaticTradingOptions]): string {
  if (field.kind === "atoms") return String(mmAtomsToVusd(Number(value)));
  if (field.kind === "percent") return String(Math.round(Number(value) * 100_000_000) / 1_000_000);
  return String(value);
}
export function automaticDraft(overrides: AutomaticOverrides): AutomaticDraft {
  return Object.fromEntries(["tradingMode", ...automaticFields.map(field => field.key)].filter(key => overrides[key as keyof AutomaticOverrides] != null).map(key => {
    const value = overrides[key as keyof AutomaticOverrides];
    const field = automaticFields.find(candidate => candidate.key === key);
    return [key, value == null ? "" : field ? automaticFieldText(field, value) : String(value)];
  }));
}
export function automaticProfile(snapshot: AutomaticSnapshot, scope: AutomaticScope, scopeId: string | null): AutomaticProfile | undefined {
  return snapshot.profiles.find(profile => profile.scope === scope && profile.scopeId === scopeId);
}
export const automaticCeilingKeys = ["capitalAtoms", "globalRiskLimitAtoms", "categoryRiskLimitAtoms", "eventRiskLimitAtoms", "dailyVolumeLimitAtoms", "monthlyVolumeLimitAtoms", "dailyStopLossAtoms", "monthlyStopLossAtoms", "maxMmFillPerOrderAtoms", "maxMmExposurePerUserAtoms"] as const;
export function automaticCentralCeiling(snapshot: AutomaticSnapshot, key: string): number | undefined {
  if (!snapshot.centralCeilings || key === "maxMmFillPerOrderAtoms" || key === "maxMmExposurePerUserAtoms" || !automaticCeilingKeys.includes(key as typeof automaticCeilingKeys[number])) return undefined;
  return snapshot.centralCeilings[(key === "categoryRiskLimitAtoms" ? "globalRiskLimitAtoms" : key) as keyof MmAtomLimits];
}
export function resolveAutomaticOptions(snapshot: AutomaticSnapshot, scope: AutomaticScope, scopeId: string | null, overrides?: AutomaticOverrides): AutomaticTradingOptions {
  const nonnull = (values?: AutomaticOverrides | null) => Object.fromEntries(Object.entries(values ?? {}).filter(([, value]) => value != null));
  const global = { ...snapshot.defaults, ...nonnull(automaticProfile(snapshot, "Global", null)?.overrides), ...(scope === "Global" ? nonnull(overrides) : {}) };
  for (const key of automaticCeilingKeys) {
    const ceiling = automaticCentralCeiling(snapshot, key);
    if (ceiling != null) global[key] = Math.min(global[key], ceiling);
  }
  if (scope === "Global") return global;
  const categoryId = scope === "Category" ? scopeId : snapshot.markets.find(market => market.marketId === scopeId)?.categoryId;
  const category = { ...global, ...nonnull(snapshot.categories.find(row => row.id === categoryId)?.inheritedOverrides), ...nonnull(automaticProfile(snapshot, "Category", categoryId ?? null)?.overrides), ...(scope === "Category" ? nonnull(overrides) : {}) };
  for (const key of automaticCeilingKeys) category[key] = Math.min(category[key], global[key]);
  category.globalRiskLimitAtoms = global.globalRiskLimitAtoms;
  const values = scope === "Category" ? category : { ...category, ...nonnull(automaticProfile(snapshot, "Market", scopeId)?.overrides), ...nonnull(overrides) };
  for (const key of automaticCeilingKeys) values[key] = Math.min(values[key], global[key]);
  values.globalRiskLimitAtoms = global.globalRiskLimitAtoms;
  return values;
}
export function automaticOverridesFromDraft(draft: AutomaticDraft): AutomaticOverrides {
  const result: Record<string, number | boolean | string | null> = {};
  for (const field of automaticFields) {
    const raw = draft[field.key]?.trim() ?? "";
    if (draft[field.key] === undefined) { result[field.key] = null; continue; }
    if (!raw) throw new Error(automaticErrorMessages.automatic_settings_invalid);
    if (field.kind === "boolean") {
      if (raw !== "true" && raw !== "false") throw new Error(automaticErrorMessages.automatic_settings_invalid);
      result[field.key] = raw === "true"; continue;
    }
    if (!/^\d+(?:\.\d{1,6})?$/.test(raw)) throw new Error(automaticErrorMessages.automatic_settings_invalid);
    const number = Number(raw);
    if (field.kind === "atoms" && number > 900_000_000_000) throw new Error(automaticErrorMessages.automatic_settings_invalid);
    if (field.kind === "percent" && !/^\d+(?:\.\d{1,4})?$/.test(raw)) throw new Error(automaticErrorMessages.automatic_settings_invalid);
    if (!Number.isFinite(number) || (field.min != null && number < field.min) || (field.max != null && number > field.max) || (field.kind === "integer" && !Number.isSafeInteger(number))) throw new Error(automaticErrorMessages.automatic_settings_invalid);
    result[field.key] = field.kind === "atoms" ? mmVusdToAtoms(raw) : field.kind === "percent" ? Math.round(number * 10_000) / 1_000_000 : number;
  }
  const mode = draft.tradingMode;
  if (mode && !automaticModes.some(item => item.value === mode)) throw new Error(automaticErrorMessages.automatic_settings_invalid);
  result.tradingMode = mode || null;
  return result as AutomaticOverrides;
}
export function automaticSettingsRequest(snapshot: AutomaticSnapshot, scope: AutomaticScope, scopeId: string | null, draft: AutomaticDraft, reason: string, confirmed = false): AutomaticSettingsRequest {
  if (reason.trim().length < 5 || reason.trim().length > 500) throw new Error("Укажите причину от 5 до 500 символов.");
  const overrides = automaticOverridesFromDraft(draft);
  const effective = resolveAutomaticOptions({ ...snapshot, profiles: snapshot.profiles.filter(profile => profile.scope !== scope || profile.scopeId !== scopeId) }, scope, scopeId, overrides);
  if (effective.minimumOrderAtoms > effective.maximumOrderAtoms || effective.minimumPriceAtoms >= effective.maximumPriceAtoms || effective.initialYesPriceAtoms < effective.minimumPriceAtoms || effective.initialYesPriceAtoms > effective.maximumPriceAtoms || effective.p2pReactivationThreshold >= effective.p2pStandbyThreshold) throw new Error(automaticErrorMessages.automatic_settings_invalid);
  return { expectedRevision: snapshot.revision, scope, scopeId, overrides, reason: reason.trim(), confirmActivation: confirmed };
}
export function theoreticalLmsrLoss(lmsrB: number, initialYesPriceAtoms = 5_000): number {
  if (!Number.isFinite(lmsrB) || lmsrB <= 0 || initialYesPriceAtoms <= 0 || initialYesPriceAtoms >= 10_000) return NaN;
  return -lmsrB * Math.log(Math.min(initialYesPriceAtoms, 10_000 - initialYesPriceAtoms) / 10_000);
}
export function filterAutomaticMarkets(markets: AutomaticMarket[], categoryId: string, mode: string, status: string, query = ""): AutomaticMarket[] {
  const needle = query.trim().toLocaleLowerCase();
  return markets.filter(market => (!categoryId || market.categoryId === categoryId) && (!mode || market.tradingMode === mode) && (!status || market.status === status) && (!needle || market.title.toLocaleLowerCase().includes(needle) || market.marketId.includes(needle)));
}
