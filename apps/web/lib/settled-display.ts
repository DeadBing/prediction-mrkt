import { outcomePolarity } from "./outcome-copy";
import type { MarketStatus, Outcome } from "./types";

export const WINNER_OUTCOME_COLOR = "#c9ff65";
export const LOSER_OUTCOME_COLOR = "#8b93a0";
export const YES_OUTCOME_COLOR = "#c9ff65";
export const NO_OUTCOME_COLOR = "#ff7b72";

export type ResolutionDisplaySource = {
  winningOutcomeId?: string | null;
  payouts?: ReadonlyArray<{ outcomeId: string; payout: number }>;
} | null | undefined;

export function isResolvedMarketStatus(status: MarketStatus): boolean {
  return status === "settled" || status === "cancelled";
}

export function hasConfirmedPayoutVector(resolution: ResolutionDisplaySource): boolean {
  return Boolean(resolution?.winningOutcomeId || (resolution?.payouts && resolution.payouts.length > 0));
}

/** Confirmed payouts exist from Resolving through Settled; last-trade odds must not overlay them. */
export function shouldShowConfirmedOutcomePresentation(
  status: MarketStatus,
  resolution: ResolutionDisplaySource,
): boolean {
  if (!hasConfirmedPayoutVector(resolution)) return status === "cancelled";
  return status === "resolving" || status === "settling" || isResolvedMarketStatus(status);
}

export function isChallengeWindowOpen(
  confirmedAt: string | null | undefined,
  challengeWindowMinutes: number | null,
  nowMs = Date.now(),
): boolean {
  if (!confirmedAt || challengeWindowMinutes === null || challengeWindowMinutes < 0) return false;
  const endsAt = Date.parse(confirmedAt) + challengeWindowMinutes * 60_000;
  return Number.isFinite(endsAt) && Number.isFinite(nowMs) && nowMs < endsAt;
}

/** Contract payout 1 VUSD → 100%, 0 → 0%. Used after settlement instead of the last trade. */
export function probabilityFromPayout(payout: number): number {
  return Math.max(0, Math.min(100, Math.round(payout * 100)));
}

export function settledOutcomeProbability(
  outcomeId: string,
  resolution: ResolutionDisplaySource,
): number | null {
  const payout = resolution?.payouts?.find((item) => item.outcomeId === outcomeId);
  return payout ? probabilityFromPayout(payout.payout) : null;
}

export function applyResolvedOutcomePresentation(
  outcomes: readonly Outcome[],
  status: MarketStatus,
  resolution: ResolutionDisplaySource,
): Outcome[] {
  const resolved = shouldShowConfirmedOutcomePresentation(status, resolution);
  const winnerId = resolution?.winningOutcomeId ?? null;
  return outcomes.map((outcome, index) => {
    const settledProbability = resolved ? settledOutcomeProbability(outcome.id, resolution) : null;
    const isWinner = resolved && winnerId !== null && outcome.id === winnerId;
    const isLoser = resolved && winnerId !== null && outcome.id !== winnerId;
    return {
      ...outcome,
      probability: settledProbability ?? outcome.probability,
      color: isWinner
        ? WINNER_OUTCOME_COLOR
        : isLoser
          ? LOSER_OUTCOME_COLOR
          : tradingOutcomeColor(outcome, index),
    };
  });
}

function tradingOutcomeColor(outcome: Outcome, index: number): string {
  const polarity = outcomePolarity(outcome);
  if (polarity === "yes") return YES_OUTCOME_COLOR;
  if (polarity === "no") return NO_OUTCOME_COLOR;
  const palette = ["#c9ff65", "#6ee7ff", "#ffb86b", "#a78bfa", "#ff7474", "#67e8b4", "#f9a8d4", "#93c5fd", "#fde047", "#d8b4fe"];
  return palette[index % palette.length];
}
