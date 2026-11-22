import { notFound } from "next/navigation";
import { OperationsPage } from "@/components/operations-page";
import { ClientStatisticsView } from "@/components/client-overview";
import { SupportWorkspace } from "@/components/support-workspace";
import { getClientData, isAdminMockMode } from "@/lib/admin-api";
import { operationModules, statisticViews, type ChatDetail, type SearchValues } from "@/lib/client-operations";
import { getAdminI18n } from "@/i18n/server";
export const dynamic = "force-dynamic";
type Props = { params: Promise<{ section: string[] }>; searchParams: Promise<SearchValues> };
export async function generateMetadata({ params }: Props) {
  const { section } = await params; const { t } = await getAdminI18n();
  return { title: t(operationModules[section.join("/")]?.title ?? (section[0] === "statistics" ? statisticViews[section[1]]?.title : "Поддержка") ?? "Панель управления") };
}
export default async function ClientSectionPage({ params, searchParams }: Props) {
  const { section } = await params; const values = await searchParams; const key = section.join("/");
  if (Object.hasOwn(operationModules, key)) return <OperationsPage moduleKey={key} values={values} />;
  if (section[0] === "statistics" && section.length === 2 && Object.hasOwn(statisticViews, section[1])) return <ClientStatisticsView view={section[1]} values={values} />;
  if (section.length === 4 && section.slice(0, 3).join("/") === "users/support/chat" && /^[a-f0-9-]{36}$/i.test(section[3])) {
    const data = await getClientData<ChatDetail | null>(`support/${section[3]}`); if (!data) notFound();
    return <SupportWorkspace key={data.conversation.id} data={data} mockMode={isAdminMockMode()} />;
  }
  notFound();
}
