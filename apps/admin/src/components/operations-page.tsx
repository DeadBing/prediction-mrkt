import { getAdminI18n } from "@/i18n/server";
import { getClientData, isAdminMockMode } from "@/lib/admin-api";
import { operationModules, queryString, type OperationPage, type RiskRule, type SearchValues } from "@/lib/client-operations";
import { OperationsWorkspace } from "./operations-workspace";
import { PageHeader } from "./ui";
export async function OperationsPage({ moduleKey, values }: { moduleKey: string; values: SearchValues }) {
  const { t } = await getAdminI18n(); const config = operationModules[moduleKey];
  const [data, rules] = await Promise.all([getClientData<OperationPage>(config.endpoint, queryString(values, config.defaults)), moduleKey === "risk" ? getClientData<RiskRule[]>("risk/rules") : Promise.resolve([])]);
  return <div className="page-stack"><PageHeader eyebrow={t(config.group)} title={t(config.title)} description={t(config.description)} /><OperationsWorkspace key={`${moduleKey}-${JSON.stringify(values)}`} moduleKey={moduleKey} data={data} values={values} rules={rules} mockMode={isAdminMockMode()} /></div>;
}
