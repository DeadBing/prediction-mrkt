import { getAdminI18n } from "@/i18n/server";

export async function generateMetadata() { const { t } = await getAdminI18n(); return { title: t("Недостаточно прав") }; }

/** Shown when the API refuses a section the administrator's role does not grant (ADR 0004). */
export default async function ForbiddenPage() {
  const { t } = await getAdminI18n();
  return (
    <section className="auth-gate">
      <div>
        <span className="eyebrow">{t("Контроль доступа")}</span>
        <h1>{t("Недостаточно прав")}</h1>
        <p>{t("Ваша роль не даёт доступа к этому разделу. Обратитесь к владельцу White Label или к администратору платформы.")}</p>
      </div>
    </section>
  );
}
