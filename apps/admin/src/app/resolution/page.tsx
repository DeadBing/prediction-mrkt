import { ResolutionWorkspace } from "@/components/resolution-workspace";
import { PageHeader } from "@/components/ui";
import { getAdminApi, isAdminMockMode } from "@/lib/admin-api";
import { getAdminI18n } from "@/i18n/server";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("Центр решений") };
}
export const dynamic = "force-dynamic";

export default async function ResolutionPage({ searchParams }: { searchParams: Promise<{ selected?: string }> }) {
  const { t } = await getAdminI18n();
  const resolutions = await getAdminApi().getResolutions();
  const { selected } = await searchParams;

  return (
    <div className="page-stack">
      <PageHeader eyebrow={t("Расчёты")} title={t("Центр решений")} description={t("Сверьте правила и evidence, проверьте preview выплат и необратимо подтвердите исход.")} />
      <ResolutionWorkspace items={resolutions} initialSelectedId={selected} mockMode={isAdminMockMode()} />
    </div>
  );
}
import type { Metadata } from "next";
