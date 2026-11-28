import type { EventSummary } from "./admin-types";

export function canResumeEmptyEvent(event: EventSummary): boolean {
  return event.marketsCount === 0 && !event.seriesKey && (!event.grouping || event.grouping === "None");
}

export function marketPublicationSlug(eventSlug: string, eventId: string, ordinal: number): string {
  const suffix = `-market-${ordinal}`;
  return eventSlug.length + suffix.length <= 100 ? eventSlug + suffix : `event-${eventId}${suffix}`;
}
