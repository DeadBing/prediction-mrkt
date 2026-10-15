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
