import type { Metadata } from "next";
import { AdminLogin } from "@/components/admin-login";
import { getAdminI18n } from "@/i18n/server";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("Вход"), description: t("Вход в операционную панель Premarex") };
}

export default function LoginPage() {
  return <AdminLogin />;
}
