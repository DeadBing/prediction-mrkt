/**
 * Outbox sequences are assigned when a row is inserted, not when its transaction commits, so events produced by
 * transactions on different markets can arrive out of order. A consumer that only refetches on an event must drop
 * exact duplicates (reconnect replays) but must never drop a late event that carries a lower sequence.
 */
export function createSequenceDeduper(capacity = 512): (sequence: number) => boolean {
  const seen = new Set<number>();
  return (sequence: number) => {
    if (!Number.isSafeInteger(sequence) || seen.has(sequence)) return false;
    seen.add(sequence);
    if (seen.size > capacity) {
      const oldest = seen.values().next().value;
      if (oldest !== undefined) seen.delete(oldest);
    }
    return true;
  };
}
