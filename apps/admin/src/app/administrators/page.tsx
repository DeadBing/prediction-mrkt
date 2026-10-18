import { AdministratorsWorkspace } from "@/components/administrators-workspace";
import { getAdminI18n } from "@/i18n/server";

export const dynamic = "force-dynamic";
export async function generateMetadata() { const { t } = await getAdminI18n(); return { title: t("Администраторы") }; }

export default function AdministratorsPage() {
  return <AdministratorsWorkspace />;
}
