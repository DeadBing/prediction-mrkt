import type { MarketMakerConfigInput, MarketMakerResponse } from "./admin-types";

export function savedMarketMakerConfig(remote: MarketMakerResponse["config"]): MarketMakerConfigInput {
  return {
    systemAccountId: remote.systemAccountId, enabled: remote.enabled, spreadAtoms: remote.spreadAtoms,
    levels: remote.levels, levelSpacingAtoms: remote.levelSpacingAtoms, quoteSize: remote.quoteSize,
    maxCashBudgetAtoms: remote.maxCashBudgetAtoms, maxInventoryPerOutcome: remote.maxInventoryPerOutcome,
  };
}

export function marketMakerStatus(snapshot: MarketMakerResponse | null, nowMilliseconds: number): string {
  if (!snapshot) return "MM не настроен";
  if (!snapshot.runtimeEnabled) return "Отключён на запуске";
  if (snapshot.state?.lastError) return "Ошибка котирования";
  if (snapshot.config.killSwitch) return "Kill switch активен";
  if (!snapshot.config.enabled) return "Котирование остановлено";
  if (!snapshot.acceptsOrders) return "Торговое окно закрыто";
  const lastRefresh = Date.parse(snapshot.state?.lastRefreshAt ?? "");
  const maxAge = Math.max(15, snapshot.refreshSeconds * 3) * 1_000;
  if (!Number.isFinite(lastRefresh) || !Number.isFinite(nowMilliseconds) ||
      nowMilliseconds - lastRefresh >= maxAge || lastRefresh > nowMilliseconds + 5_000)
    return "Нет свежего подтверждения Worker";
  return snapshot.activeQuotes > 0 ? "Котирование активно" : "Котировки отсутствуют";
}
