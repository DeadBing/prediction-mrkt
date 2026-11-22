import type { Metadata } from "next";
import { CorrectionReviewQueue } from "@/components/correction-review-queue";
import { DisputeQueue } from "@/components/dispute-queue";
import { Badge, PageHeader, Stat } from "@/components/ui";
import { getAdminI18n } from "@/i18n/server";
import { getAdminApi, getAdminSession, isAdminMockMode } from "@/lib/admin-api";
import { hasPermission } from "@/lib/auth-api";
import { formatNumber, formatVusdFromAtoms } from "@/lib/format";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("Споры по решениям") };
}

export const dynamic = "force-dynamic";

export default async function DisputesPage() {
  const { locale, t } = await getAdminI18n();
  const api = getAdminApi();
  // A white-label role reads its own clients' disputes; incidents and corrections are platform operations (ADR 0004).
  const platform = hasPermission(await getAdminSession(), "platform.markets");
  const [disputes, incidents, corrections] = await Promise.all([
    api.getDisputes(),
    platform ? api.getResolutionIncidents() : Promise.resolve([]),
    platform ? api.getResolutionCorrections() : Promise.resolve([]),
  ]);
  const pending = disputes.filter((dispute) => dispute.status === "PendingReview");
  const reservedBondAtoms = disputes
    .filter((dispute) => dispute.bondStatus === "Reserved")
    .reduce((total, dispute) => total + dispute.bondAtoms, 0);

  return (
    <div className="page-stack">
      <PageHeader
        eyebrow={t("Resolution safety")}
        title={t("Споры по решениям")}
        description={t("Проверьте позицию на момент закрытия, eligibility snapshot и аргументы участника до финансового решения по залогу.")}
      />
      <div className="summary-row">
        <Stat label={t("Ожидают проверки")} value={formatNumber(pending.length, locale)} hint={t("блокируют settlement")} tone={pending.length ? "warning" : "positive"} />
        <Stat label={t("Приняты")} value={formatNumber(disputes.filter((dispute) => dispute.status === "Accepted").length, locale)} hint={platform ? t("открытых инцидентов · {count}", { count: formatNumber(incidents.length, locale) }) : t("по текущему снимку")} tone="info" />
        <Stat label={t("Залог в резерве")} value={formatVusdFromAtoms(reservedBondAtoms, true, locale)} hint={t("по текущему снимку")} tone={reservedBondAtoms ? "warning" : "positive"} />
        <Stat label={t("Всего в выборке")} value={formatNumber(disputes.length, locale)} hint={t("последние 100 споров")} tone="neutral" />
      </div>
      <section className="panel panel--flush">
        <DisputeQueue
          canManage={platform}
          initialDisputes={disputes}
          openIncidentIds={incidents.map((incident) => incident.id)}
          proposedCorrectionIncidentIds={corrections.map((correction) => correction.incidentId)}
          mockMode={isAdminMockMode()}
        />
      </section>
      {platform && <section className="panel panel--flush" aria-labelledby="correction-review-heading">
        <div className="panel__header">
          <div><h2 id="correction-review-heading">{t("Correction proposals")}</h2><p>{t("Append-only revisions: подтверждение выполняет второй администратор, отклонение оставляет инцидент открытым.")}</p></div>
          <Badge tone={corrections.length ? "warning" : "positive"} dot>{t("На проверке · {count}", { count: formatNumber(corrections.length, locale) })}</Badge>
        </div>
        <CorrectionReviewQueue initialCorrections={corrections} mockMode={isAdminMockMode()} />
      </section>}
    </div>
  );
}
