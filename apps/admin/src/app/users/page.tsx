import { OperationsPage } from "@/components/operations-page";
import type { SearchValues } from "@/lib/client-operations";
import { getAdminI18n } from "@/i18n/server";
export const dynamic = "force-dynamic";
export async function generateMetadata() { const { t } = await getAdminI18n(); return { title: t("Пользователи") }; }
export default async function UsersPage({ searchParams }: { searchParams: Promise<SearchValues> }) {
  return <OperationsPage moduleKey="users" values={await searchParams} />;
}
