import type { PricePoint } from "./types";

/** Canonical conversion: 10_000 atoms = 1 VUSD. */
const ATOMS_PER_VUSD = 10_000;

export interface ProfileEquityPoint {
  at: string;
  scoreAtoms: number;
}

/**
 * Turns the public score series into chart points. Equal timestamps keep the response order so a
 * zero baseline and a same-instant settlement stay in cumulative sequence.
 */
export function profileEquityCurve(points: readonly ProfileEquityPoint[]): PricePoint[] {
  return points
    .map((point, index) => ({ point, index }))
    .filter(({ point }) => Number.isFinite(point.scoreAtoms) && Number.isFinite(Date.parse(point.at)))
    .sort((left, right) => {
      const delta = Date.parse(left.point.at) - Date.parse(right.point.at);
      return delta === 0 ? left.index - right.index : delta;
    })
    .map(({ point }) => ({ at: point.at, value: point.scoreAtoms / ATOMS_PER_VUSD }));
}

export interface PlottedProfileEquityPoint {
  at: string;
  value: number;
  x: number;
  y: number;
}

export interface ProfileEquityPlot {
  points: PlottedProfileEquityPoint[];
  startsAt: string;
  endsAt: string;
  /** The right edge is the supplied clock. A later final settlement keeps the edge on that settlement instead. */
  endsNow: boolean;
}

const CHART_WIDTH = 100;
const CHART_BOTTOM = 36;
const CHART_VALUE_TRAVEL = 30;

/** Clock supplied to {@link plotProfileEquity}. Kept out of the server component so render does not call `Date.now`. */
export function profileEquityNowMs(): number {
  return Date.now();
}

/**
 * Places score points by their timestamps. The horizontal domain runs from the first point to the
 * later of the last point and `nowMs`, so a stale settlement is not drawn at the "now" edge.
 * Until that edge the last score is held: it is still the score at the later instant. Events that
 * share a timestamp share an x position and stay in cumulative order.
 */
export function plotProfileEquity(points: readonly PricePoint[], nowMs: number): ProfileEquityPlot | null {
  const timed = points
    .map((point, index) => ({ point, index, ms: Date.parse(point.at) }))
    .filter(({ point, ms }) => Number.isFinite(point.value) && Number.isFinite(ms))
    .sort((left, right) => left.ms - right.ms || left.index - right.index);
  if (timed.length < 2) return null;

  const start = timed[0].ms;
  const last = timed[timed.length - 1];
  const clockKnown = Number.isFinite(nowMs);
  const end = clockKnown ? Math.max(last.ms, nowMs) : last.ms;
  const endsNow = clockKnown && nowMs >= last.ms;
  const span = end - start;
  const samples = timed.map(({ point, ms }) => ({ at: point.at, value: point.value, ms }));
  if (end > last.ms) samples.push({ at: new Date(nowMs).toISOString(), value: last.point.value, ms: nowMs });

  const min = Math.min(...samples.map((sample) => sample.value));
  const max = Math.max(...samples.map((sample) => sample.value));
  const valueSpan = Math.max(1, max - min);
  const xFor = (ms: number) => (span <= 0 ? 0 : ((ms - start) / span) * CHART_WIDTH);
  const yFor = (value: number) => CHART_BOTTOM - ((value - min) / valueSpan) * CHART_VALUE_TRAVEL;

  return {
    startsAt: timed[0].point.at,
    endsAt: endsNow && end > last.ms ? samples[samples.length - 1].at : last.point.at,
    endsNow,
    points: samples.map((sample) => ({
      at: sample.at,
      value: sample.value,
      x: xFor(sample.ms),
      y: yFor(sample.value),
    })),
  };
}
