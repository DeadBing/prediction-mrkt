import { ResolutionWorkspace } from "@/components/resolution-workspace";
import { PageHeader } from "@/components/ui";
import { getAdminApi, isAdminApiConfigured } from "@/lib/admin-api";

export const metadata = { title: "Центр решений" };
export const dynamic = "force-dynamic";

export default async function ResolutionPage() {
  const resolutions = await getAdminApi().getResolutions();

  return (
    <div className="page-stack">
      <PageHeader eyebrow="Расчёты" title="Центр решений" description="Сверьте правила и evidence, проверьте preview выплат и необратимо подтвердите исход." />
      <ResolutionWorkspace items={resolutions} mockMode={!isAdminApiConfigured()} />
    </div>
  );
}
