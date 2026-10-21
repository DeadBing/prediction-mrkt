export const mmLimitFields = [
  { key: "capital", label: "Капитал MM", tip: "Капитал Premarex, выделенный для обеспечения собственных сделок." },
  { key: "globalRiskLimit", label: "Глобальный лимит риска", tip: "Максимальный возможный убыток Premarex по всем незавершённым событиям в худшем сценарии." },
  { key: "eventRiskLimit", label: "Лимит риска события", tip: "Максимальный возможный убыток Premarex по одному событию." },
  { key: "dailyVolumeLimit", label: "Дневной лимит объёма", tip: "Максимальная суммарная стоимость сделок, исполненных с участием Premarex за сутки." },
  { key: "monthlyVolumeLimit", label: "Месячный лимит объёма", tip: "Максимальная суммарная стоимость сделок, исполненных с участием Premarex за месяц." },
  { key: "maxOrderSize", label: "Максимальный размер заявки", tip: "Максимальная стоимость одной пользовательской заявки, которую может исполнить Premarex." },
  { key: "dailyStopLoss", label: "Дневной стоп-лосс", tip: "Максимальный реализованный убыток за сутки, после которого новые MM-исполнения останавливаются." },
  { key: "monthlyStopLoss", label: "Месячный стоп-лосс", tip: "Максимальный реализованный убыток за месяц, после которого Market Making отключается." },
] as const;
export type MmLimitKey = typeof mmLimitFields[number]["key"];
export type MmLimits = Record<MmLimitKey, number>;
export type MmOverrides = Record<MmLimitKey, number | null>;
export type MmAtomLimits = { [K in MmLimitKey as `${K}Atoms`]: number };
export type MmAtomOverrides = { [K in MmLimitKey as `${K}Atoms`]: number | null };
export type MmMode = "EXCHANGE_ONLY" | "EXCHANGE_WITH_MM";
export const mmErrorMessages: Record<string, string> = {
  mm_model_unsupported: "Для этого рынка нет поддерживаемой модели MM",
  mm_model_market_not_found: "Рынок для оценки MM не найден",
  mm_model_insufficient_data: "Недостаточно независимых данных для оценки MM",
  mm_model_source_unavailable: "Источник данных модели MM недоступен или не прошёл проверку",
  mm_model_stale_source: "Данные источника модели MM устарели",
  mm_model_result_known: "Наблюдение уже началось или результат известен: оценка MM запрещена",
  mm_model_extreme_probability: "Оценка модели за пределами 1–99%: котирование остановлено",
  mm_model_approval_required: "Нужна действующая оценка и согласованная версия модели MM",
  mm_model_binding_changed: "Вопрос или источник рынка изменился: согласуйте модель MM заново",
  mm_model_invalid_evidence: "Доказательства оценки MM не прошли проверку",
  mm_settings_invalid: "Проверьте лимиты, категории и параметры котировок.",
  mm_settings_revision_conflict: "Настройки изменены другим администратором. Обновите данные.",
  mm_super_admin_required: "Изменять Market Making может только SUPER_ADMIN.",
  mm_activation_confirmation_required: "Подтвердите включение Market Making.",
  mm_risk_increase_confirmation_required: "Подтвердите увеличение лимитов риска.",
  mm_daily_pause_active: "Дневной стоп-лосс действует до окончания суток UTC. Возобновите MM вручную после этого срока.",
  mm_category_invalid: "Категория отсутствует, неактивна или указана повторно.",
  mm_runtime_risk_limit_exceeded: "Глобальный риск превышает утверждённый лимит запуска MM.",
  mm_platform_stopped: "Глобальный kill switch активен",
  mm_categories_required: "Выберите хотя бы одну категорию для Market Making.",
  mm_positive_limits_required: "Перед включением задайте положительные лимиты капитала, риска, объёма, заявки и стоп-лосса.",
  mm_capital_insufficient_funds: "Недостаточно выделенного капитала MM.",
  mm_risk_engine_not_ready: "Risk Engine не готов к активации.",
  mm_components_unhealthy: "Компоненты MM сообщают об ошибке. Устраните причину перед включением.",
  mm_quote_preflight_failed: "Предварительная проверка котировок MM не пройдена.",
  mm_worker_heartbeat_stale: "Нет свежего подтверждения Worker",
  mm_daily_stop_loss_reached: "Достигнут дневной стоп-лосс. Новые исполнения MM остановлены.",
  mm_monthly_stop_loss_reached: "Достигнут месячный стоп-лосс. Market Making отключён.",
  mm_fair_value_required: "Укажите источник, вероятности и срок оценки до 15 минут",
  mm_fair_value_expired: "Срок оценки MM истёк",
  mm_treasury_unavailable: "Не найден счёт Treasury для выделения капитала MM.",
  mm_pnl_basis_legacy: "Исторический капитал MM не имеет подтверждённой базы P&L. Дождитесь settlement прежних позиций.",
  mm_history_legacy: "История MM не подтверждена для расчёта лимитов. Требуется проверка прежних операций.",
  mm_global_mode_off: "Глобальный режим Market Making отключён.",
  mm_category_disabled: "Market Making отключён в категории этого рынка.",
  mm_daily_volume_limit: "Достигнут дневной лимит объёма MM.",
  mm_monthly_volume_limit: "Достигнут месячный лимит объёма MM.",
  mm_global_risk_limit: "Достигнут глобальный лимит риска MM.",
  mm_event_risk_limit: "Достигнут лимит риска события MM.",
  mm_exchange_only: "Глобальный режим Market Making отключён.",
  mm_capital_approval_required: "Сначала подтвердите риск-капитал как SUPER_ADMIN",
  mm_pnl_history_incomplete: "История MM неполна. Исполнения остановлены до проверки финансового результата.",
  mm_pnl_history_unavailable: "История MM недоступна. Исполнения остановлены до проверки финансового результата.",
  mm_pnl_basis_reconciliation_required: "Исторический капитал MM не имеет подтверждённой базы P&L. Дождитесь settlement прежних позиций.",
  mm_ledger_unhealthy: "Ledger сообщил о нарушении балансов. Market Making остановлен.",
  mm_category_daily_stop_loss_reached: "Достигнут дневной стоп-лосс категории. Требуется ручное возобновление после окончания суток UTC.",
  mm_category_monthly_stop_loss_reached: "Достигнут месячный стоп-лосс категории. Требуется ручное повторное включение.",
  mm_daily_stop_loss: "Достигнут дневной стоп-лосс. Новые исполнения MM остановлены.",
  mm_monthly_stop_loss: "Достигнут месячный стоп-лосс. Market Making отключён.",
  mm_category_risk_limit_exceeded: "Достигнут лимит риска категории MM.",
  mm_global_risk_limit_exceeded: "Достигнут глобальный лимит риска MM.",
  mm_event_risk_limit_exceeded: "Достигнут лимит риска события MM.",
  mm_settings_unavailable: "Настройки Market Making недоступны. Обновите данные и проверьте состояние системы.",
  mm_capital_limit_exceeded: "Выделение средств превышает глобальный лимит капитала MM.",
  mm_category_capital_limit_exceeded: "Выделение средств превышает лимит капитала MM в категории.",
  market_maker_runtime_disabled: "System MM отключён конфигурацией запуска",
};

export interface BackendMarketMakingSnapshot {
  settings: { mode: MmMode; revision: number; limits: MmAtomLimits; quoteLevels: number; baseQuoteSize: number; stopReason?: string | null; dailyPausedUntil?: string | null };
  metrics: { status: string; availableCapitalAtoms: number; currentRiskAtoms: number; dailyVolumeAtoms: number; monthlyVolumeAtoms: number; dailyPnlAtoms: number; monthlyPnlAtoms: number; activeMmOrders: number; dailyPeriodStart?: string; monthlyPeriodStart?: string };
  categories: Array<{ categoryId: string; slug: string; title: string; enabled: boolean; overrides: MmAtomOverrides; effectiveLimits: MmAtomLimits; currentRiskAtoms: number; dailyVolumeAtoms: number; monthlyVolumeAtoms: number; dailyPnlAtoms: number; monthlyPnlAtoms: number; activeMmOrders: number; stopReason?: string | null; dailyPausedUntil?: string | null }>;
  activationBlockers: string[]; runtimeEnabled: boolean; canManage: boolean; updatedAt: string;
}
export interface MarketMakingSnapshot {
  settings: { mode: MmMode; revision: number; limits: MmLimits; quoteLevels: number; baseQuoteSize: number; stopReason?: string | null; dailyPausedUntil?: string | null };
  metrics: { status: string; availableCapital: number; currentRisk: number; dailyVolume: number; monthlyVolume: number; dailyPnl: number; monthlyPnl: number; activeMmOrders: number; dailyPeriodStart?: string; monthlyPeriodStart?: string };
  categories: Array<{ categoryId: string; slug: string; title: string; enabled: boolean; overrides: MmOverrides; effectiveLimits: MmLimits; currentRisk: number; dailyVolume: number; monthlyVolume: number; dailyPnl: number; monthlyPnl: number; activeMmOrders: number; stopReason?: string | null; dailyPausedUntil?: string | null }>;
  activationBlockers: string[]; runtimeEnabled: boolean; canManage: boolean; updatedAt: string;
}
export interface MarketMakingDraft {
  mode: MmMode; limits: Record<MmLimitKey, string>; quoteLevels: string; baseQuoteSize: string;
  categories: Array<{ categoryId: string; enabled: boolean; overrides: Record<MmLimitKey, string> }>;
}
export interface MarketMakingUpdate {
  expectedRevision: number; mode: MmMode; limits: MmAtomLimits; quoteLevels: number; baseQuoteSize: number;
  categories: Array<{ categoryId: string; enabled: boolean; overrides: MmAtomOverrides }>;
  confirmActivation: boolean; confirmRiskIncrease: boolean; reason: string;
}

export const mmMetricFields = [
  { key: "status", label: "Состояние MM", tip: "Текущее состояние собственного маркет-мейкера Premarex." },
  { key: "availableCapital", label: "Доступный капитал", tip: "Свободный капитал, доступный для новых MM-сделок." },
  { key: "currentRisk", label: "Текущий риск", tip: "Текущий потенциальный убыток в худшем сценарии относительно установленного лимита." },
  { key: "dailyVolume", label: "Дневной объём", tip: "Сумма исполненных MM-сделок за текущие сутки." },
  { key: "monthlyVolume", label: "Месячный объём", tip: "Сумма исполненных MM-сделок за текущий месяц." },
  { key: "dailyPnl", label: "Дневной P&L", tip: "Реализованный финансовый результат MM за текущие сутки." },
  { key: "monthlyPnl", label: "Месячный P&L", tip: "Реализованный финансовый результат MM за текущий месяц." },
  { key: "activeMmOrders", label: "Активные заявки MM", tip: "Количество активных неисполненных заявок Premarex." },
] as const;

export const mmQuoteFields = [
  { key: "quoteLevels", label: "Уровни котировок", tip: "Максимальное количество ценовых уровней, на которых Premarex может одновременно выставлять заявки с каждой стороны стакана. По умолчанию — 3." },
  { key: "baseQuoteSize", label: "Базовый размер котировки", tip: "Базовое количество контрактов в одной котировке Premarex. Фактический объём может уменьшаться в зависимости от доступной ликвидности и риска. По умолчанию — 4." },
] as const;

export function mmAtomsToVusd(atoms: number): number {
  if (!Number.isSafeInteger(atoms)) throw new Error("Суммы MM выходят за допустимый диапазон точного учёта.");
  return atoms / 10_000;
}
const mappedLimits = (values: MmAtomLimits): MmLimits => Object.fromEntries(mmLimitFields.map(({ key }) => [key, mmAtomsToVusd(values[`${key}Atoms`])])) as MmLimits;
export function mapMarketMakingSnapshot(remote: BackendMarketMakingSnapshot): MarketMakingSnapshot {
  const money = (value: { currentRiskAtoms: number; dailyVolumeAtoms: number; monthlyVolumeAtoms: number; dailyPnlAtoms: number; monthlyPnlAtoms: number }) => ({ currentRisk: mmAtomsToVusd(value.currentRiskAtoms), dailyVolume: mmAtomsToVusd(value.dailyVolumeAtoms), monthlyVolume: mmAtomsToVusd(value.monthlyVolumeAtoms), dailyPnl: mmAtomsToVusd(value.dailyPnlAtoms), monthlyPnl: mmAtomsToVusd(value.monthlyPnlAtoms) });
  return {
    ...remote, settings: { ...remote.settings, limits: mappedLimits(remote.settings.limits) },
    metrics: { ...money(remote.metrics), status: remote.metrics.status, availableCapital: mmAtomsToVusd(remote.metrics.availableCapitalAtoms), activeMmOrders: remote.metrics.activeMmOrders, dailyPeriodStart: remote.metrics.dailyPeriodStart, monthlyPeriodStart: remote.metrics.monthlyPeriodStart },
    categories: remote.categories.map((category) => ({ categoryId: category.categoryId, slug: category.slug, title: category.title, enabled: category.enabled,
      overrides: Object.fromEntries(mmLimitFields.map(({ key }) => [key, category.overrides[`${key}Atoms`] == null ? null : mmAtomsToVusd(category.overrides[`${key}Atoms`]!)])) as MmOverrides,
      effectiveLimits: mappedLimits(category.effectiveLimits), ...money(category), activeMmOrders: category.activeMmOrders, stopReason: category.stopReason, dailyPausedUntil: category.dailyPausedUntil })),
  };
}

export function marketMakingDraft(snapshot: MarketMakingSnapshot): MarketMakingDraft {
  return { mode: snapshot.settings.mode, limits: Object.fromEntries(mmLimitFields.map(({ key }) => [key, String(snapshot.settings.limits[key])])) as MarketMakingDraft["limits"],
    quoteLevels: String(snapshot.settings.quoteLevels), baseQuoteSize: String(snapshot.settings.baseQuoteSize),
    categories: snapshot.categories.map((category) => ({ categoryId: category.categoryId, enabled: category.enabled,
      overrides: Object.fromEntries(mmLimitFields.map(({ key }) => [key, category.overrides[key] == null ? "" : String(category.overrides[key])])) as MarketMakingDraft["limits"] })) };
}

/** Parse the decimal text directly so sub-atom amounts are never silently rounded. */
export function mmVusdToAtoms(value: string): number {
  if (!/^\d+(?:\.\d{1,4})?$/.test(value.trim())) throw new Error("Укажите неотрицательные суммы VUSD с точностью до четырёх знаков.");
  const [whole, decimal = ""] = value.trim().split(".");
  const atoms = Number(whole) * 10_000 + Number(decimal.padEnd(4, "0"));
  if (!Number.isSafeInteger(atoms)) throw new Error("Сумма превышает допустимый диапазон.");
  return atoms;
}

export function marketMakingUpdate(snapshot: MarketMakingSnapshot, draft: MarketMakingDraft, reason: string, confirmed = false): MarketMakingUpdate {
  const integer = (text: string, max: number) => { if (!/^[1-9]\d*$/.test(text) || !Number.isSafeInteger(Number(text))) throw new Error("Глубина и размер котировки должны быть положительными целыми числами."); if (Number(text) > max) throw new Error("Укажите от 1 до 10 уровней и от 1 до 1 000 000 контрактов в котировке."); return Number(text); };
  return { expectedRevision: snapshot.settings.revision, mode: draft.mode,
    limits: Object.fromEntries(mmLimitFields.map(({ key }) => [`${key}Atoms`, mmVusdToAtoms(draft.limits[key])])) as MmAtomLimits,
    quoteLevels: integer(draft.quoteLevels, 10), baseQuoteSize: integer(draft.baseQuoteSize, 1_000_000),
    categories: draft.categories.map((category) => ({ categoryId: category.categoryId, enabled: category.enabled,
      overrides: Object.fromEntries(mmLimitFields.map(({ key }) => [`${key}Atoms`, category.overrides[key].trim() ? mmVusdToAtoms(category.overrides[key]) : null])) as MmAtomOverrides })),
    confirmActivation: confirmed && draft.mode === "EXCHANGE_WITH_MM", confirmRiskIncrease: confirmed, reason: reason.trim() };
}

export function changedMmParameters(snapshot: MarketMakingSnapshot, draft: MarketMakingDraft): Array<{ label: string; before: string; after: string; categoryId?: string }> {
  const saved = marketMakingDraft(snapshot);
  const changes: Array<{ label: string; before: string; after: string; categoryId?: string }> = [];
  const add = (label: string, before: string, after: string, categoryId?: string) => { if (before !== after && !(before && after && Number(before) === Number(after))) changes.push({ label, before, after, categoryId }); };
  add("Режим MM", saved.mode, draft.mode);
  for (const { key, label } of mmLimitFields) add(label, saved.limits[key], draft.limits[key]);
  for (const { key, label } of mmQuoteFields) add(label, saved[key], draft[key]);
  for (const category of draft.categories) {
    const old = saved.categories.find((candidate) => candidate.categoryId === category.categoryId);
    if (!old) continue;
    add("Участие категории", String(old.enabled), String(category.enabled), category.categoryId);
    for (const { key, label } of mmLimitFields) add(label, old.overrides[key], category.overrides[key], category.categoryId);
  }
  return changes;
}

export function increasesMmRisk(snapshot: MarketMakingSnapshot, draft: MarketMakingDraft): boolean {
  if (mmLimitFields.some(({ key }) => Number(draft.limits[key]) > snapshot.settings.limits[key])) return true;
  return draft.categories.some((category) => {
    const saved = snapshot.categories.find((candidate) => candidate.categoryId === category.categoryId);
    return saved && (category.enabled && !saved.enabled || mmLimitFields.some(({ key }) => {
      const next = Math.min(Number(draft.limits[key]), category.overrides[key] === "" ? Number(draft.limits[key]) : Number(category.overrides[key]));
      return next > saved.effectiveLimits[key];
    }));
  });
}

export const mmUsagePercent = (used: number, limit: number) => limit > 0 ? Math.max(0, used / limit * 100) : used > 0 ? 100 : 0;
export const mmUtcPeriods = (updatedAt: string) => ({ day: updatedAt.slice(0, 10), month: updatedAt.slice(0, 7) });

export const mmStatusLabels: Record<string, string> = {
  Off: "Отключён", OFF: "Отключён", ExchangeOnly: "Отключён", EXCHANGE_ONLY: "Отключён",
  Active: "Активен", ON: "Активен", Running: "Активен", EXCHANGE_WITH_MM: "Активен",
  DailyPaused: "Дневная пауза", DailyStopLoss: "Дневной стоп-лосс", MonthlyStopped: "Остановлен на месяц", MonthlyStopLoss: "Месячный стоп-лосс",
  Stopped: "Остановлен", Paused: "Пауза", Blocked: "Активация заблокирована", RuntimeDisabled: "Отключён на запуске",
  DAILY_PAUSED: "Дневная пауза", STOPPED: "Остановлен",
  VOLUME_PAUSED: "Пауза по объёму",
  STALE: "Нет свежей оценки или подтверждения Worker",
};
