import { PageHeader, Stat } from "@/components/ui";
import { UsersTable } from "@/components/users-table";
import { getAdminApi, isAdminApiConfigured } from "@/lib/admin-api";
import { formatVusdFromAtoms } from "@/lib/format";

export const metadata = { title: "Пользователи" };
export const dynamic = "force-dynamic";

export default async function UsersPage() {
  const users = await getAdminApi().getUsers();
  const reserved = users.reduce((sum, user) => sum + user.reservedAtoms, 0);

  return (
    <div className="page-stack">
      <PageHeader eyebrow="Участники" title="Пользователи" description="Баланс, активность и блокировка доступа без прямого вмешательства в ledger." />
      <div className="summary-row">
        <Stat label="Активные пользователи" value={String(users.filter((user) => user.status === "active").length)} hint={`из ${users.length} в текущей выборке`} tone="positive" />
        <Stat label="Требуют проверки" value={String(users.filter((user) => user.status === "review").length)} hint="по серверным сигналам" tone="warning" />
        <Stat label="Средства в holds" value={formatVusdFromAtoms(reserved, true)} hint="в текущей выборке" tone="info" />
        <Stat label="Заблокированы" value={String(users.filter((user) => user.status === "blocked").length)} hint="доступ отозван" tone="danger" />
      </div>
      <section className="panel panel--flush">
        <UsersTable initialUsers={users} mockMode={!isAdminApiConfigured()} />
      </section>
    </div>
  );
}
