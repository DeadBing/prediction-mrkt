export const tradingFeeRateFields = [
  { key: "takerFeeRate", label: "Ставка Taker", tip: "Комиссия за исполнение против существующей ликвидности: количество × ставка × цена × (1 − цена). По умолчанию — 0.04." },
  { key: "makerFeeRate", label: "Ставка Maker", tip: "Комиссия за заявку, которая сначала размещается в стакане и исполняется позднее. По умолчанию — 0." },
] as const;
export type TradingFeeRateKey = typeof tradingFeeRateFields[number]["key"];
export const tradingFeeMetricFields = [
  { key: "todayRevenueAtoms", label: "Комиссионный доход за сегодня", tip: "Фактически начисленные торговые комиссии с начала текущих суток UTC." },
  { key: "monthRevenueAtoms", label: "Комиссионный доход за месяц", tip: "Фактически начисленные торговые комиссии с начала текущего месяца UTC." },
  { key: "totalTradingVolumeAtoms", label: "Общий торговый объём", tip: "Суммарная стоимость фактически исполненных контрактов за всё время, без торговых комиссий." },
  { key: "effectiveFeeRate", label: "Эффективная ставка комиссии", tip: "Комиссионный доход за всё время, делённый на торговый объём за тот же период. При нулевом объёме — 0%." },
] as const;
export const tradingFeeErrorMessages: Record<string, string> = {
  trading_fee_rate_invalid: "Укажите ставку от 0 до 1 с точностью до шести знаков.",
  trading_fee_category_invalid: "Категория не найдена или указана повторно.",
  trading_fee_settings_revision_conflict: "Настройки комиссий изменены другим администратором. Обновите данные.",
  trading_fee_super_admin_required: "Изменять торговые комиссии может только SUPER_ADMIN.",
};
export interface TradingFeeSettings {
  revision: number; takerFeeRate: number; makerFeeRate: number; canEdit: boolean; observedAt: string;
  categories: Array<{ categoryId: string; slug: string; title: string; takerFeeRate: number | null; makerFeeRate: number | null; effectiveTakerFeeRate: number; effectiveMakerFeeRate: number }>;
}
export interface TradingFeeRevenue {
  todayRevenueAtoms: number; monthRevenueAtoms: number; totalRevenueAtoms: number; totalTradingVolumeAtoms: number;
  effectiveFeeRate: number; observedAt: string; todayStart: string; monthStart: string;
  categories: Array<{ categoryId: string; title: string; revenueAtoms: number; tradingVolumeAtoms: number; effectiveFeeRate: number }>;
}
export interface TradingFeeSnapshot { settings: TradingFeeSettings; revenue: TradingFeeRevenue }
export interface TradingFeeDraft {
  takerFeeRate: string; makerFeeRate: string;
  categories: Array<{ categoryId: string; takerFeeRate: string; makerFeeRate: string }>;
}
export interface TradingFeeUpdate {
  expectedRevision: number; takerFeeRate: number; makerFeeRate: number;
  categories: Array<{ categoryId: string; takerFeeRate: number | null; makerFeeRate: number | null }>;
}
export function tradingFeeDraft(snapshot: TradingFeeSnapshot): TradingFeeDraft {
  return { takerFeeRate: String(snapshot.settings.takerFeeRate), makerFeeRate: String(snapshot.settings.makerFeeRate),
    categories: snapshot.settings.categories.map(category => ({ categoryId: category.categoryId,
      takerFeeRate: category.takerFeeRate == null ? "" : String(category.takerFeeRate),
      makerFeeRate: category.makerFeeRate == null ? "" : String(category.makerFeeRate) })) };
}
export function parseTradingFeeRate(value: string): number {
  const text = value.trim();
  if (!/^\d+(?:\.\d{1,6})?$/.test(text) || Number(text) > 1) throw new Error(tradingFeeErrorMessages.trading_fee_rate_invalid);
  return Number(text);
}
export function tradingFeeUpdate(snapshot: TradingFeeSnapshot, draft: TradingFeeDraft): TradingFeeUpdate {
  return { expectedRevision: snapshot.settings.revision, takerFeeRate: parseTradingFeeRate(draft.takerFeeRate),
    makerFeeRate: parseTradingFeeRate(draft.makerFeeRate), categories: draft.categories.map(category => ({ categoryId: category.categoryId,
      takerFeeRate: category.takerFeeRate.trim() === "" ? null : parseTradingFeeRate(category.takerFeeRate),
      makerFeeRate: category.makerFeeRate.trim() === "" ? null : parseTradingFeeRate(category.makerFeeRate) })) };
}
export function tradingFeeVusd(atoms: number): number {
  if (!Number.isSafeInteger(atoms) || atoms < 0) throw new Error("Сумма комиссий выходит за допустимый диапазон точного учёта.");
  return atoms / 10_000;
}
export function formatTradingFeeAtoms(atoms: number, locale: "ru" | "en"): string {
  return `${tradingFeeVusd(atoms).toLocaleString(locale === "en" ? "en-US" : "ru-RU", { maximumFractionDigits: 4 })} VUSD`;
}
export function formatTradingFeeRate(rate: number, locale: "ru" | "en"): string {
  return `${(rate * 100).toLocaleString(locale === "en" ? "en-US" : "ru-RU", { maximumFractionDigits: 6 })}%`;
}
