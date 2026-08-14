import type { Metadata } from "next";
import type { ReactNode } from "react";
import { AdminShell } from "@/components/admin-shell";
import { brandName } from "@/lib/brand";
import { AdminI18nProvider } from "@/i18n/provider";
import { getAdminI18n } from "@/i18n/server";
import { isAdminMockMode } from "@/lib/admin-api";
import "./globals.css";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return {
    applicationName: brandName,
    title: { default: `${brandName} · ${t("Управление рынком")}`, template: `%s · ${brandName}` },
    description: t("Операционная панель prediction market"),
  };
}

export default async function RootLayout({ children }: Readonly<{ children: ReactNode }>) {
  const { locale } = await getAdminI18n();
  return (
    <html lang={locale}>
      <body>
        <AdminI18nProvider locale={locale}>
          <AdminShell mockMode={isAdminMockMode()}>{children}</AdminShell>
        </AdminI18nProvider>
      </body>
    </html>
  );
}
