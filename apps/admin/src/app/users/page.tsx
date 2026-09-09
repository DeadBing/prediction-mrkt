import type { Metadata } from "next";
import { PageHeader, Stat } from "@/components/ui";
import { UsersTable } from "@/components/users-table";
import { getAdminApi, isAdminMockMode } from "@/lib/admin-api";
import { formatNumber, formatVusdFromAtoms } from "@/lib/format";
import { getAdminI18n } from "@/i18n/server";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("Пользователи") };
}
export const dynamic = "force-dynamic";

export default async function UsersPage({ searchParams }: { searchParams: Promise<{ q?: string }> }) {
  const { locale, t } = await getAdminI18n();
  const query = await searchParams;
  const users = await getAdminApi().getUsers(query.q);
  const reserved = users.reduce((sum, user) => sum + user.reservedAtoms, 0);

  return (
    <div className="page-stack">
      <PageHeader eyebrow={t("Участники")} title={t("Пользователи")} description={t("Баланс, доступ и назначение администраторов. Для назначения нужен аккаунт с email и паролем.")} />
      <div className="summary-row">
        <Stat label={t("Активные пользователи")} value={formatNumber(users.filter((user) => user.status === "active").length, locale)} hint={t("В текущей выборке · {count}", { count: formatNumber(users.length, locale) })} tone="positive" />
        <Stat label={t("Требуют проверки")} value={formatNumber(users.filter((user) => user.status === "review").length, locale)} hint={t("по серверным сигналам")} tone="warning" />
        <Stat label={t("Средства в holds")} value={formatVusdFromAtoms(reserved, true, locale)} hint={t("в текущей выборке")} tone="info" />
        <Stat label={t("Заблокированы")} value={formatNumber(users.filter((user) => user.status === "blocked").length, locale)} hint={t("доступ отозван")} tone="danger" />
      </div>
      <section className="panel panel--flush">
        <UsersTable key={query.q ?? ""} initialUsers={users} initialQuery={query.q ?? ""} mockMode={isAdminMockMode()} />
      </section>
    </div>
  );
}
