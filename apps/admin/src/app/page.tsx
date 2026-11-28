import Link from "next/link";
import { ClientDashboardView } from "@/components/client-overview";
import { Icon } from "@/components/icon";
import { getAdminApi, getAdminSession } from "@/lib/admin-api";
import { hasPermission } from "@/lib/auth-api";
import { permissionForMetricRoute } from "@/lib/admin-navigation";
import { getAdminI18n } from "@/i18n/server";
export const dynamic = "force-dynamic";
export default async function DashboardPage() {
  const { t } = await getAdminI18n();
  // Market operations are platform-wide: a white-label administrator's control panel shows its own clients only.
  const session = await getAdminSession();
  const operations = session && (session.isSuperAdmin || hasPermission(session, "platform.operations")) ? await getAdminApi().getDashboard() : null;
  return <div className="page-stack"><ClientDashboardView />
    {operations ? <section className="panel"><div className="panel__header"><div><h2>{t("Рыночные операции")}</h2><p>{t("Очереди решений, расчёты и состояние фоновых процессов")}</p></div><Link href="/jobs" className="text-link">{t("Диагностика")}</Link></div>
      <div className="queue-grid">{operations.queues.map(queue => {
        const permission = permissionForMetricRoute(queue.href);
        const className = "queue-card queue-card--" + queue.tone;
        const content = <><span className="queue-card__copy"><strong>{t(queue.title)}</strong><small>{t(queue.description)}</small></span><b>{queue.count}</b></>;
        return permission && hasPermission(session, permission)
          ? <Link href={queue.href} className={className} key={queue.id}>{content}<Icon name="arrow-right" width={16} height={16} /></Link>
          : <article className={className} key={queue.id}>{content}</article>;
      })}</div>
    </section> : null}</div>;
}
