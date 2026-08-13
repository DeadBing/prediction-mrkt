import type { Metadata } from "next";
import { notFound, redirect } from "next/navigation";
import { EventPageContent } from "@/components/event-page-content";
import { predictionMarketApi } from "@/lib/api";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";

export const dynamic = "force-dynamic";

interface EventByIdPageProps {
  params: Promise<{ id: string }>;
}

export async function generateMetadata({ params }: EventByIdPageProps): Promise<Metadata> {
  const locale = await getServerLocale();
  const { id } = await params;
  const predictionEvent = await predictionMarketApi.getEvent(id);
  return {
    title: predictionEvent?.title ?? pick(locale, "Событие не найдено", "Event not found"),
    alternates: predictionEvent ? { canonical: `/events/id/${predictionEvent.id}` } : undefined,
  };
}

export default async function EventByIdPage({ params }: EventByIdPageProps) {
  const { id } = await params;
  const predictionEvent = await predictionMarketApi.getEvent(id);
  if (!predictionEvent) notFound();

  // An event that carries a single question adds a navigation step without adding information, so it collapses
  // to that market. The same rule keeps legacy container events out of the grouped view.
  if (predictionEvent.grouping === "none" || predictionEvent.markets.length < 2) {
    redirect(`/markets/id/${predictionEvent.markets[0].id}`);
  }

  return <EventPageContent event={predictionEvent} />;
}
