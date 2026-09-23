"use client";
import { useRouter } from "next/navigation";
import { useAdminI18n } from "@/i18n/provider";
import { Icon } from "./icon";
export function RefreshButton() {
  const router = useRouter(); const { t } = useAdminI18n();
  return <button className="button button--secondary" type="button" onClick={() => router.refresh()}><Icon name="refresh" width={16} height={16} />{t("Обновить")}</button>;
}
