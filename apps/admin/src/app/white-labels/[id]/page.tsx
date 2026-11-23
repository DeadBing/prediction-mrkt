import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { LocalDateTime } from "@/components/local-date-time";
import { Badge, ButtonLink, PageHeader } from "@/components/ui";
import { WhiteLabelSettings } from "@/components/white-label-settings";
import { WhiteLabelVisibilityControl } from "@/components/white-label-visibility-control";
import { canReadBrands, hasPermission } from "@/lib/auth-api";
import { getAdminI18n } from "@/i18n/server";
import { getAdminApi, getAdminSession, isAdminMockMode } from "@/lib/admin-api";
import type { Tone, WhiteLabelStatus } from "@/lib/admin-types";

export const dynamic = "force-dynamic";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("Настройки бренда") };
}

const statusTone: Record<WhiteLabelStatus, Tone> = {
  Active: "positive",
  Draft: "neutral",
  Suspended: "danger",
};

export default async function WhiteLabelSettingsPage({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  const { t } = await getAdminI18n();
  const brand = await getAdminApi().getWhiteLabel(id);
  if (!brand) notFound();
  // The site switch and publication decide whether a white label exists for its clients: super admin only (ADR 0004).
  const session = await getAdminSession();
  const superAdmin = session?.isSuperAdmin === true;
  const platform = session?.isPlatform === true;

  const statusLabel: Record<WhiteLabelStatus, string> = {
    Active: t("Опубликован"),
    Draft: t("Черновик"),
    Suspended: t("Приостановлен"),
  };

  return (
    <div className="page-stack">
      <PageHeader
        eyebrow={t("White label")}
        title={brand.name}
        description={t("Статус на сайте и Branding: название, логотипы, favicon и цветовая схема бренда.")}
        actions={(
          <>
            {platform && canReadBrands(session) ? <ButtonLink href="/white-labels" icon="arrow-left" variant="secondary">{t("Назад к брендам")}</ButtonLink> : null}
            {/* The brand page lives in the public application, so this leaves the admin router on purpose. */}
            <a className="button button--ghost" href={brand.previewPath} target="_blank" rel="noreferrer">{t("Открыть страницу")}</a>
          </>
        )}
      />

      <section className="panel wl-facts">
        <div><span>{t("Статус")}</span><Badge tone={statusTone[brand.status]} dot>{statusLabel[brand.status]}</Badge></div>
        <div><span>Slug</span><code>{brand.slug}</code></div>
        <div><span>{t("Домен")}</span>{brand.host ?? <em>{t("не привязан")}</em>}</div>
        <div><span>{t("Автор")}</span>{brand.ownerHandle ? `@${brand.ownerHandle}` : <em>{t("оператор")}</em>}</div>
        <div><span>{t("Обновлён")}</span><LocalDateTime value={brand.updatedAt} /></div>
      </section>

      {superAdmin ? <WhiteLabelVisibilityControl brand={brand} mockMode={isAdminMockMode()} /> : null}

      {hasPermission(session, "wl-settings.manage") && <WhiteLabelSettings brand={brand} mockMode={isAdminMockMode()} />}
    </div>
  );
}
