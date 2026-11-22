import { AdministratorsWorkspace } from "@/components/administrators-workspace";
import { demoSettingsSeed } from "@/lib/admin-settings-demo-seed";
import { isAdminMockMode } from "@/lib/admin-api";
import { getAdminI18n } from "@/i18n/server";

export const dynamic = "force-dynamic";
export async function generateMetadata() { const { t } = await getAdminI18n(); return { title: t("Администраторы") }; }

export default function AdministratorsPage() {
  return <AdministratorsWorkspace demo={isAdminMockMode() ? demoSettingsSeed() : undefined} />;
}
