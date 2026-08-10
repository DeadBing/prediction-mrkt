import type { Metadata } from "next";
import type { ReactNode } from "react";
import { AdminShell } from "@/components/admin-shell";
import { isAdminApiConfigured } from "@/lib/admin-api";
import "./globals.css";

export const metadata: Metadata = {
  title: {
    default: "Пульс · Управление рынком",
    template: "%s · Пульс",
  },
  description: "Операционная панель prediction market",
};

export default function RootLayout({ children }: Readonly<{ children: ReactNode }>) {
  return (
    <html lang="ru">
      <body>
        <AdminShell mockMode={!isAdminApiConfigured()}>{children}</AdminShell>
      </body>
    </html>
  );
}
