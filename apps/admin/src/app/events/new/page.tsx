import type { Metadata } from "next";
import { EventWizard } from "@/components/event-wizard";
import { getAdminI18n } from "@/i18n/server";
import { redirect } from "next/navigation";
import { hasPermission } from "@/lib/auth-api";
import { getAdminSession, isAdminMockMode } from "@/lib/admin-api";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("Новое событие") };
}
export const dynamic = "force-dynamic";

export default async function NewEventPage() {
  if (!hasPermission(await getAdminSession(), "platform.markets")) redirect("/forbidden");
  const { locale } = await getAdminI18n();
  return <EventWizard key={locale} mockMode={isAdminMockMode()} />;
}
