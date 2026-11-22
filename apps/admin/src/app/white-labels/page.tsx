import type { Metadata } from "next";
import Link from "next/link";
import { redirect } from "next/navigation";
import { canReadBrands } from "@/lib/auth-api";
import { Badge, ButtonLink, PageHeader, Stat } from "@/components/ui";
import { LocalDateTime } from "@/components/local-date-time";
import { getAdminApi, getAdminSession } from "@/lib/admin-api";
import type { Tone, WhiteLabelStatus, WhiteLabelSummary } from "@/lib/admin-types";
import { formatNumber } from "@/lib/format";
import { getAdminI18n } from "@/i18n/server";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("White label") };
}

export const dynamic = "force-dynamic";

const statusTone: Record<WhiteLabelStatus, Tone> = {
  Active: "positive",
  Draft: "neutral",
  Suspended: "danger",
};

export default async function WhiteLabelsPage() {
  const { locale, t } = await getAdminI18n();
  const session = await getAdminSession();
  if (!session) redirect("/login");
  if (!canReadBrands(session)) redirect("/forbidden");
  if (!session.isPlatform && session.whiteLabelId) redirect(`/white-labels/${session.whiteLabelId}`);
  const catalog = await getAdminApi().getWhiteLabels();
  const statusLabel: Record<WhiteLabelStatus, string> = {
    Active: t("Опубликован"),
    Draft: t("Черновик"),
    Suspended: t("Приостановлен"),
  };
  const active = catalog.items.filter((brand) => brand.status === "Active").length;
  const drafts = catalog.items.filter((brand) => brand.status === "Draft").length;
  const selfService = catalog.items.filter((brand) => brand.ownerUserId).length;

  return (
    <div className="page-stack">
      <PageHeader
        eyebrow={t("Бренды")}
        title={t("White label")}
        description={t("Бренды, собранные в конструкторе и созданные операторами. Публикация привязывает бренд к домену, поэтому она остаётся ручным шагом.")}
      />

      <div className="summary-row">
        <Stat label={t("Опубликованы")} value={formatNumber(active, locale)} hint={t("отдаются на своём домене")} tone="positive" />
        <Stat label={t("Черновики")} value={formatNumber(drafts, locale)} hint={t("домен ещё не привязан")} tone="info" />
        <Stat label={t("Из конструктора")} value={formatNumber(selfService, locale)} hint={t("создано участниками")} tone="neutral" />
        <Stat
          label={t("Всего брендов")}
          value={formatNumber(catalog.total, locale)}
          hint={catalog.total > catalog.items.length
            ? t("показаны первые {count}", { count: formatNumber(catalog.items.length, locale) })
            : t("показаны все")}
          tone={catalog.total > catalog.items.length ? "warning" : "neutral"}
        />
      </div>

      {catalog.items.length === 0 ? (
        <section className="panel">
          <p>{t("Пока нет ни одного бренда. Первый появится после сохранения в конструкторе.")}</p>
        </section>
      ) : (
        <section className="panel panel--flush">
          <table className="data-table">
            <thead>
              <tr>
                <th>{t("Бренд")}</th>
                <th>{t("Статус")}</th>
                <th>{t("Домен")}</th>
                <th>{t("Автор")}</th>
                <th>{t("Палитра")}</th>
                <th>{t("Обновлён")}</th>
                <th>{t("Действия")}</th>
              </tr>
            </thead>
            <tbody>
              {catalog.items.map((brand) => (
                <tr key={brand.id}>
                  <td>
                    <div className="wl-row__brand">
                      <Link href={`/white-labels/${brand.id}`}><strong>{brand.name}</strong></Link>
                      <code>{brand.slug}</code>
                    </div>
                  </td>
                  <td>
                    <Badge tone={statusTone[brand.status]} dot>{statusLabel[brand.status]}</Badge>
                    {brand.isDefault ? <Badge tone="info">{t("По умолчанию")}</Badge> : null}
                    {brand.disabledAt ? <Badge tone="danger">{t("Отключён на сайте")}</Badge> : null}
                  </td>
                  <td>{brand.host ?? <span className="wl-row__muted">{t("не привязан")}</span>}</td>
                  <td>
                    {brand.ownerHandle
                      ? <span className="wl-row__owner">{brand.ownerDisplayName ?? brand.ownerHandle}<small>@{brand.ownerHandle}</small></span>
                      : <span className="wl-row__muted">{t("оператор")}</span>}
                  </td>
                  <td><PaletteSwatches brand={brand} emptyLabel={t("нет палитры")} /></td>
                  <td><LocalDateTime value={brand.updatedAt} /></td>
                  <td>
                    <div className="wl-row__actions">
                      <ButtonLink href={`/white-labels/${brand.id}`} icon="settings" variant="secondary">{t("Настроить")}</ButtonLink>
                      {/* The brand page lives in the public application, so this leaves the admin router on purpose. */}
                      <a className="button button--ghost" href={brand.previewPath} target="_blank" rel="noreferrer">
                        {t("Открыть")}
                      </a>
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      )}
    </div>
  );
}

function PaletteSwatches({ brand, emptyLabel }: { brand: WhiteLabelSummary; emptyLabel: string }) {
  if (!brand.colorSchemes.length) return <span className="wl-row__muted">{emptyLabel}</span>;

  return (
    <div className="wl-row__schemes">
      {brand.colorSchemes.map((scheme) => (
        <span className="wl-row__scheme" key={scheme.id} title={`${scheme.name} · ${scheme.mode}`}>
          <em>{scheme.mode === "Light" ? "L" : "D"}</em>
          {([scheme.palette.background, scheme.palette.surface, scheme.palette.accent, scheme.palette.textPrimary]).map((color, index) => (
            <i key={`${scheme.id}-${index}`} style={{ background: color }} aria-hidden="true" />
          ))}
        </span>
      ))}
    </div>
  );
}
