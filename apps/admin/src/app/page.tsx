import Link from "next/link";
import { ClientDashboardView } from "@/components/client-overview";
import { Icon } from "@/components/icon";
import { getAdminApi } from "@/lib/admin-api";
import { getAdminI18n } from "@/i18n/server";
export const dynamic = "force-dynamic";
export default async function DashboardPage() {
  const { t } = await getAdminI18n(); const operations = await getAdminApi().getDashboard();
  return <div className="page-stack"><ClientDashboardView />
    <section className="panel"><div className="panel__header"><div><h2>{t("Рыночные операции")}</h2><p>{t("Очереди решений, расчёты и состояние фоновых процессов")}</p></div><Link href="/jobs" className="text-link">{t("Диагностика")}</Link></div>
      <div className="queue-grid">{operations.queues.map(queue => <Link href={queue.href} className={"queue-card queue-card--" + queue.tone} key={queue.id}><span className="queue-card__copy"><strong>{t(queue.title)}</strong><small>{t(queue.description)}</small></span><b>{queue.count}</b><Icon name="arrow-right" width={16} height={16} /></Link>)}</div>
    </section></div>;
}
