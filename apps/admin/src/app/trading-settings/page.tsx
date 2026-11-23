import { TradingSettingsWorkspace } from "@/components/trading-settings-workspace";
import { demoSettingsSeed } from "@/lib/admin-settings-demo-seed";
import { isAdminMockMode } from "@/lib/admin-api";
import { getAdminI18n } from "@/i18n/server";

export const dynamic = "force-dynamic";
export async function generateMetadata() { const { t } = await getAdminI18n(); return { title: t("Настройки торговли") }; }

export default function TradingSettingsPage() {
  return <TradingSettingsWorkspace demo={isAdminMockMode() ? demoSettingsSeed() : undefined} />;
}
