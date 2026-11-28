import type { Metadata } from "next";
import { EventWizard } from "@/components/event-wizard";
import { getAdminI18n } from "@/i18n/server";
import { notFound, redirect } from "next/navigation";
import { hasPermission } from "@/lib/auth-api";
import { getAdminApi, getAdminSession, isAdminMockMode } from "@/lib/admin-api";
import { canResumeEmptyEvent } from "@/lib/event-publication";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("Новое событие") };
}
export const dynamic = "force-dynamic";

export default async function NewEventPage({ searchParams }: { searchParams: Promise<{ eventId?: string }> }) {
  if (!hasPermission(await getAdminSession(), "platform.markets")) redirect("/forbidden");
  const { locale } = await getAdminI18n();
  const { eventId } = await searchParams;
  const event = eventId ? await getAdminApi().getEvent(eventId) : null;
  if (eventId && (!event || !canResumeEmptyEvent(event))) notFound();
  const resume = event ? { id: event.id, slug: event.slug ?? event.id, title: event.title, category: event.category } : undefined;
  return <EventWizard key={`${locale}-${event?.id ?? "new"}`} mockMode={isAdminMockMode()} resume={resume} />;
}
