import { mapMarketMakingSnapshot, mmLimitFields, type BackendMarketMakingSnapshot, type MarketMakingSnapshot, type MarketMakingUpdate, type MmAtomLimits, type MmAtomOverrides } from "./market-making";

export function createMockMarketMakingSnapshot(): MarketMakingSnapshot {
  const limits = { capitalAtoms: 5_000_000, globalRiskLimitAtoms: 2_000_000, eventRiskLimitAtoms: 500_000, dailyVolumeLimitAtoms: 10_000_000, monthlyVolumeLimitAtoms: 100_000_000, maxOrderSizeAtoms: 100_000, dailyStopLossAtoms: 300_000, monthlyStopLossAtoms: 1_000_000 };
  return mapMarketMakingSnapshot({ settings: { mode: "EXCHANGE_ONLY", revision: 0, limits, quoteLevels: 3, baseQuoteSize: 4 },
    metrics: { status: "Off", availableCapitalAtoms: 5_000_000, currentRiskAtoms: 0, dailyVolumeAtoms: 0, monthlyVolumeAtoms: 0, dailyPnlAtoms: 0, monthlyPnlAtoms: 0, activeMmOrders: 0 },
    categories: [{ slug: "crypto", title: "Криптовалюты" }, { slug: "sports", title: "Спорт" }, { slug: "politics", title: "Политика" }, { slug: "economics", title: "Экономика" }, { slug: "weather", title: "Погода" }, { slug: "science", title: "Наука" }].map(({ slug, title }) => ({ categoryId: `mock-${slug}`, slug, title, enabled: false,
      overrides: Object.fromEntries(mmLimitFields.map(({ key }) => [`${key}Atoms`, null])) as MmAtomOverrides, effectiveLimits: limits,
      currentRiskAtoms: 0, dailyVolumeAtoms: 0, monthlyVolumeAtoms: 0, dailyPnlAtoms: 0, monthlyPnlAtoms: 0, activeMmOrders: 0 })),
    activationBlockers: [], runtimeEnabled: true, canManage: true, updatedAt: new Date().toISOString() });
}

export function applyMockMarketMakingUpdate(snapshot: MarketMakingSnapshot, input: MarketMakingUpdate): MarketMakingSnapshot {
  if (input.expectedRevision !== snapshot.settings.revision) throw new Error("Настройки изменены другим администратором. Обновите данные.");
  if (input.mode === "EXCHANGE_WITH_MM" && !input.categories.some((category) => category.enabled)) throw new Error("Выберите хотя бы одну категорию для Market Making.");
  const atoms = (value: number) => Math.round(value * 10_000);
  const metrics = (value: MarketMakingSnapshot["metrics"] | MarketMakingSnapshot["categories"][number]) => ({ currentRiskAtoms: atoms(value.currentRisk), dailyVolumeAtoms: atoms(value.dailyVolume), monthlyVolumeAtoms: atoms(value.monthlyVolume), dailyPnlAtoms: atoms(value.dailyPnl), monthlyPnlAtoms: atoms(value.monthlyPnl), activeMmOrders: input.mode === "EXCHANGE_ONLY" ? 0 : value.activeMmOrders });
  const remote: BackendMarketMakingSnapshot = { ...snapshot,
    settings: { mode: input.mode, revision: snapshot.settings.revision + 1, limits: input.limits, quoteLevels: input.quoteLevels, baseQuoteSize: input.baseQuoteSize },
    metrics: { ...metrics(snapshot.metrics), status: input.mode === "EXCHANGE_ONLY" ? "Off" : "Active", availableCapitalAtoms: atoms(snapshot.metrics.availableCapital) },
    categories: snapshot.categories.map((category) => { const next = input.categories.find((candidate) => candidate.categoryId === category.categoryId)!;
      return { slug: category.slug, title: category.title, ...metrics(category), ...next,
        effectiveLimits: Object.fromEntries(mmLimitFields.map(({ key }) => [`${key}Atoms`, Math.min(input.limits[`${key}Atoms`], next.overrides[`${key}Atoms`] ?? input.limits[`${key}Atoms`])])) as MmAtomLimits }; }),
    updatedAt: new Date().toISOString() };
  return mapMarketMakingSnapshot(remote);
}
