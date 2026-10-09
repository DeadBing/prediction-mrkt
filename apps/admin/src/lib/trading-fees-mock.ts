import { tradingFeeErrorMessages, type TradingFeeSnapshot, type TradingFeeUpdate } from "./trading-fees";

export function createMockTradingFeeSnapshot(): TradingFeeSnapshot {
  const observedAt = new Date().toISOString();
  const categories = [{ categoryId: "mock-crypto", slug: "crypto", title: "Криптовалюты" },
    { categoryId: "mock-sports", slug: "sports", title: "Спорт" },
    { categoryId: "mock-natural", slug: "natural", title: "Природа" },
    { categoryId: "mock-economics", slug: "economics", title: "Экономика" }];
  return { settings: { revision: 0, takerFeeRate: 0.04, makerFeeRate: 0, canEdit: true, observedAt,
    categories: categories.map(category => ({ ...category, takerFeeRate: null, makerFeeRate: null, effectiveTakerFeeRate: 0.04, effectiveMakerFeeRate: 0 })) },
    revenue: { todayRevenueAtoms: 0, monthRevenueAtoms: 0, totalRevenueAtoms: 0, totalTradingVolumeAtoms: 0,
      effectiveFeeRate: 0, observedAt, todayStart: `${observedAt.slice(0, 10)}T00:00:00Z`, monthStart: `${observedAt.slice(0, 7)}-01T00:00:00Z`,
      categories: categories.map(category => ({ categoryId: category.categoryId, title: category.title, revenueAtoms: 0, tradingVolumeAtoms: 0, effectiveFeeRate: 0 })) } };
}
export function applyMockTradingFeeUpdate(snapshot: TradingFeeSnapshot, input: TradingFeeUpdate): TradingFeeSnapshot {
  if (!snapshot.settings.canEdit) throw new Error(tradingFeeErrorMessages.trading_fee_super_admin_required);
  if (input.expectedRevision !== snapshot.settings.revision) throw new Error(tradingFeeErrorMessages.trading_fee_settings_revision_conflict);
  const rates = [input.takerFeeRate, input.makerFeeRate, ...input.categories.flatMap(category => [category.takerFeeRate, category.makerFeeRate])];
  if (rates.some(rate => rate != null && (!Number.isFinite(rate) || rate < 0 || rate > 1 || Number(rate.toFixed(6)) !== rate))) throw new Error(tradingFeeErrorMessages.trading_fee_rate_invalid);
  if (new Set(input.categories.map(category => category.categoryId)).size !== input.categories.length || input.categories.some(category => !snapshot.settings.categories.some(current => current.categoryId === category.categoryId))) throw new Error(tradingFeeErrorMessages.trading_fee_category_invalid);
  return { ...snapshot, settings: { ...snapshot.settings, revision: snapshot.settings.revision + 1, observedAt: new Date().toISOString(), takerFeeRate: input.takerFeeRate, makerFeeRate: input.makerFeeRate,
    categories: snapshot.settings.categories.map(category => { const rates = input.categories.find(item => item.categoryId === category.categoryId);
      return { ...category, takerFeeRate: rates?.takerFeeRate ?? null, makerFeeRate: rates?.makerFeeRate ?? null,
        effectiveTakerFeeRate: rates?.takerFeeRate ?? input.takerFeeRate, effectiveMakerFeeRate: rates?.makerFeeRate ?? input.makerFeeRate }; }) } };
}
