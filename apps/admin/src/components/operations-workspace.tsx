"use client";

import Link from "next/link";
import { useAdminSession } from "./admin-shell";
import { changeLoginAccountBlock } from "@/lib/admin-client-api";
import { hasPermission } from "@/lib/auth-api";
import { usePathname, useRouter } from "next/navigation";
import { useState, type FormEvent } from "react";
import { useAdminI18n } from "@/i18n/provider";
import { clientOperation, changeUserBlock } from "@/lib/admin-client-api";
import { amountAtoms, isOperationReadOnly, cellValue, countryFlag, dateInputValue, documentTypes, formQuery, operationModules, riskNames, statusNames,
  type ClientUser, type Field, type OperationModule, type OperationPage, type OperationRow, type RiskRule, type SearchValues } from "@/lib/client-operations";
import { formatVusdFromAtoms } from "@/lib/format";
import { Icon } from "./icon";
import { LocalDateTime } from "./local-date-time";
import { Badge } from "./ui";

export function OperationFilters({ fields, values, pathname }: { fields: Field[]; values: SearchValues; pathname: string }) {
  const { t } = useAdminI18n(); const router = useRouter();
  const [invalid, setInvalid] = useState(false);
  function apply(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); const data = new FormData(event.currentTarget);
    const from = data.get("from") || data.get("registeredFrom"); const to = data.get("to") || data.get("registeredTo");
    if (from && to && String(from) > String(to)) { setInvalid(true); return; }
    setInvalid(false); const query = formQuery(data); router.push(`${pathname}${query ? `?${query}` : ""}`);
  }
  return <form className="ops-filters" onSubmit={apply}>
    <div className="ops-filters__grid">{fields.map(field => {
      const raw = values[field.key]; const value = Array.isArray(raw) ? raw[0] : raw;
      return <label className="ops-field" key={field.key}><span>{t(field.label)}</span>
        {field.type === "select" ? <select aria-label={t(field.label)} name={field.key} defaultValue={value ?? ""}><option value="">{t("Все")}</option>{field.options?.map(option => <option key={option} value={option}>{t(statusNames[option] ?? option)}</option>)}</select>
          : <input name={field.key} type={field.type ?? "text"} maxLength={field.key === "country" ? 2 : 512} required={field.required}
            defaultValue={field.type === "date" ? dateInputValue(value, field.key === "to" || field.key === "registeredTo") : value ?? ""} />}
      </label>;
    })}</div>
    <div className="ops-filters__footer"><span>{t("Даты фильтров — UTC")}</span><div><Link className="button button--ghost" href={pathname}>{t("Сбросить")}</Link><button className="button button--primary" type="submit"><Icon name="filter" width={15} height={15} />{t("Применить")}</button></div></div>
    {invalid ? <p className="inline-feedback inline-feedback--error" role="alert">{t("Проверьте фильтры и диапазон дат")}</p> : null}
  </form>;
}

export function ClientIdentity({ user }: { user?: ClientUser | null }) {
  const { t } = useAdminI18n();
  if (!user) return <span className="muted-value">{t("Неизвестный пользователь")}</span>;
  return <Link href={`/users?userId=${encodeURIComponent(user.id)}`} className="ops-identity"><span className="ops-identity__flag" aria-label={user.country ?? t("Страна не указана")}>{countryFlag(user.country) || <Icon name="users" width={18} height={18} />}</span>
    <span><strong>{user.displayName}</strong><small>{user.email}</small><small className="ops-id">{user.id}</small></span></Link>;
}

export function OperationsWorkspace({ moduleKey, data, values, mockMode, rules = [] }: { moduleKey: string; data: OperationPage; values: SearchValues; mockMode: boolean; rules?: RiskRule[] }) {
  const config = operationModules[moduleKey]; const pathname = usePathname(); const router = useRouter(); const { locale, t } = useAdminI18n();
  const session = useAdminSession();
  const canWrite = hasPermission(session, `${config.endpoint}.manage`);
  const canManageRules = hasPermission(session, "platform.risk-rules");
  const [panel, setPanel] = useState<{ row?: OperationRow; create?: boolean } | null>(null);
  const [rulesOpen, setRulesOpen] = useState(false); const [evaluation, setEvaluation] = useState(false); const [error, setError] = useState("");
  const pageHref = (page: number) => { const query = new URLSearchParams(); for (const [key, value] of Object.entries(values)) if (value) query.set(key, Array.isArray(value) ? value[0] : value); query.set("page", String(page)); return `${pathname}?${query}`; };
  const formatCell = (row: OperationRow, column: OperationModule["columns"][number]) => {
    const value = cellValue(row, column.key);
    if (column.format === "user") return <ClientIdentity user={config.endpoint === "users" ? row as unknown as ClientUser : row.user} />;
    if (value === null || value === undefined || value === "") return <span className="muted-value">—</span>;
    if (column.format === "date") return <LocalDateTime value={String(value)} />;
    if (column.format === "money") return <span className="ops-money">{formatVusdFromAtoms(Number(value), false, locale)}</span>;
    if (column.format === "country") return <span>{countryFlag(String(value))} {String(value)}</span>;
    if (column.format === "login") return <Badge tone={value ? "positive" : "danger"}>{t(value ? "Успешно" : "Ошибка")}</Badge>;
    if (column.format === "status") return <Badge tone={["Approved", "Completed", "active", "Reviewed"].includes(String(value)) ? "positive" : ["Critical", "Failed", "Rejected", "blocked"].includes(String(value)) ? "danger" : ["Pending", "Requested", "Waiting", "High"].includes(String(value)) ? "warning" : "neutral"}>{t(statusNames[String(value)] ?? String(value))}</Badge>;
    return <span className={column.key === "id" || column.key.includes("accountId") ? "ops-id" : ""}>{String(value)}</span>;
  };
  async function evaluate() {
    setEvaluation(true); setError(""); try { await clientOperation("risk/evaluate", {}); router.refresh(); }
    catch (e) { setError(e instanceof Error ? e.message : t("Ошибка операции")); } finally { setEvaluation(false); }
  }
  return <>
    <section className="panel panel--flush"><OperationFilters key={JSON.stringify(values)} fields={config.filters} values={values} pathname={pathname} /></section>
    {config.notice ? <p className="ops-notice"><Icon name="help" width={18} height={18} /><span>{t(config.notice)}</span></p> : null}
    {mockMode ? <p className="ops-notice">{t("Демонстрационный режим: изменения доступны при подключении API.")}</p> : null}
    <section className="panel panel--flush">
      <div className="panel__header"><div><h2>{t(config.title)} <span className="ops-count">{data.total}</span></h2><p>{t("Снимок")}: <LocalDateTime value={data.observedAt} /></p></div>
        <div className="ops-actions"><button type="button" className="button button--secondary" onClick={() => router.refresh()}><Icon name="refresh" width={15} height={15} />{t("Обновить")}</button>
          {canWrite && config.create ? <button type="button" className="button button--primary" onClick={() => setPanel({ create: true })} disabled={mockMode}><Icon name="plus" width={15} height={15} />{t("Добавить")}</button> : null}
          {config.endpoint === "risk" ? <><button type="button" className="button button--secondary" onClick={() => setRulesOpen(true)}>{t("Правила и пороги")}</button>{canManageRules && <button className="button button--primary" type="button" disabled={mockMode || evaluation} onClick={() => void evaluate()}>{t(evaluation ? "Проверка…" : "Проверить сейчас")}</button>}</> : null}
        </div></div>
      {error ? <p className="ops-notice inline-feedback--error" role="alert">{t(error)}</p> : null}
      <div className="table-scroll"><table className="data-table ops-table"><thead><tr>{config.columns.map(column => <th key={column.key}>{t(column.label)}</th>)}<th>{t("Действие")}</th></tr></thead>
        <tbody>{data.items.map((row, index) => <tr key={row.id ?? `${row.user?.id}-${row.matchType}-${index}`}>
          {config.columns.map(column => <td key={column.key}>{formatCell(row, column)}</td>)}
          <td>{config.endpoint === "support" ? <Link href={`/users/support/chat/${row.id}`} className="button button--secondary">{t("Открыть")}</Link>
            : <button type="button" className="button button--secondary" onClick={() => setPanel({ row })}>{t("Подробнее")}</button>}</td>
        </tr>)}{!data.items.length ? <tr><td colSpan={config.columns.length + 1}><div className="table-empty"><Icon name={config.endpoint === "crosses" ? "search" : "archive"} width={28} height={28} /><strong>{t(config.endpoint === "crosses" && !values.userId ? "Укажите ID пользователя" : "Записи не найдены")}</strong><span>{t("Измените фильтры или дождитесь новых записей.")}</span></div></td></tr> : null}</tbody>
      </table></div>
      <div className="table-footer"><span>{t("Показано {visible} из {total}", { visible: data.items.length, total: data.total })}</span><div className="ops-actions">
        {data.page > 1 ? <Link className="button button--secondary" href={pageHref(data.page - 1)}>{t("Назад")}</Link> : null}<span>{t("Страница {page}", { page: data.page })}</span>
        {data.page * data.pageSize < data.total ? <Link className="button button--secondary" href={pageHref(data.page + 1)}>{t("Далее")}</Link> : null}</div></div>
    </section>
    {panel ? <OperationDialog canWrite={canWrite} config={config} panel={panel} mockMode={mockMode} close={() => setPanel(null)} /> : null}
    {rulesOpen ? <dialog className="ops-dialog ops-dialog--wide" ref={node => { if (node && !node.open) node.showModal(); }} onCancel={() => setRulesOpen(false)}><div className="ops-dialog__header"><h2>{t("Правила и пороги")}</h2><button className="button button--ghost" autoFocus onClick={() => setRulesOpen(false)} aria-label={t("Закрыть")}><Icon name="x" width={20} height={20} /></button></div>
      <p>{t("Денежные пороги указаны в атомах: 10 000 = 1 VUSD. Общие IP и устройства — число аккаунтов, быстрый вывод — минуты, относительные пороги — проценты.")}</p>
      {rules.map(rule => <RiskRuleEditor key={`${rule.code}-${rule.revision}`} rule={rule} mockMode={mockMode} canManage={canManageRules} />)}{!rules.length ? <p>{t("Записи не найдены")}</p> : null}</dialog> : null}
  </>;
}

function OperationDialog({ canWrite, config, panel, mockMode, close }: { canWrite: boolean; config: OperationModule; panel: { row?: OperationRow; create?: boolean }; mockMode: boolean; close: () => void }) {
  const { t, locale } = useAdminI18n(); const router = useRouter(); const [pending, setPending] = useState(false); const [error, setError] = useState("");
  const [idempotencyKey] = useState(() => crypto.randomUUID());
  const row = panel.row; const user = config.endpoint === "users" ? row as unknown as ClientUser : row?.user;
  const select = (name: string, label: string, options: readonly string[], value?: string) => <label className="ops-field"><span>{t(label)}</span><select aria-label={t(label)} name={name} defaultValue={value} required>{options.map(value => <option key={value} value={value}>{t(statusNames[value] ?? value)}</option>)}</select></label>;
  const input = (name: string, label: string, value = "", required = true, type = "text", maxLength = 200) => <label className="ops-field"><span>{t(label)}</span><input name={name} defaultValue={value} required={required} type={type} maxLength={maxLength} /></label>;
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); const form = new FormData(event.currentTarget); const action = String(form.get("action") ?? ""); const reason = String(form.get("reason") ?? "");
    setPending(true); setError("");
    try {
      if (panel.create && config.create === "document") {
        const expiry = String(form.get("expiresAt") ?? ""); if (expiry) form.set("expiresAt", `${expiry}T23:59:59.999Z`);
        await clientOperation("documents", form);
      } else if (panel.create && config.create === "payment") {
        await clientOperation("payments", { userId: form.get("userId"), direction: config.defaults?.direction, amountAtoms: amountAtoms(String(form.get("amount"))), method: form.get("method"), paymentAccount: form.get("paymentAccount"), idempotencyKey, reason });
      } else if (panel.create && config.create === "chat") {
        const created = await clientOperation<{ id: string }>("support", { userId: form.get("userId"), subject: form.get("subject"), text: form.get("text"), idempotencyKey });
        close(); router.push(`/users/support/chat/${created.id}`); return;
      } else if (config.endpoint === "users" && user) {
        if (action === "block" && !window.confirm(t("Заблокировать {email}? Активные cookie-сессии будут отозваны.", { email: user.email }))) return;
        if (action === "block" || action === "unblock") await changeUserBlock(user.id, action, { reason });
        else await clientOperation(`users/${user.id}/details`, { country: form.get("country"), phone: form.get("phone"), isPartner: form.get("isPartner") === "true", note: form.get("note"), revision: user.revision, reason }, "PUT");
      } else if (row?.id) {
        await clientOperation(`${config.endpoint}/${row.id}/${config.endpoint === "sessions" ? "revoke" : "review"}`, { status: form.get("status") ?? "Revoked", revision: row.revision ?? 0, reason });
      }
      close(); router.refresh();
    } catch (e) { setError(e instanceof Error ? e.message === "operations_invalid_amount" ? t("Укажите положительную сумму с точностью до четырёх знаков") : e.message : t("Ошибка операции")); }
    finally { setPending(false); }
  }
  const isSuperAdmin = useAdminSession()?.isSuperAdmin === true;
  async function changeLogin(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!user?.loginAccountId || !isSuperAdmin || typeof user.loginAccountBlocked !== "boolean" || pending || mockMode) return;
    const next = !user.loginAccountBlocked;
    const reason = String(new FormData(event.currentTarget).get("reason") ?? "").trim();
    if (!window.confirm(t(next ? "Заблокировать вход этого клиента на всех брендах?" : "Восстановить вход этого клиента на всех брендах?"))) return;
    setPending(true); setError("");
    try { await changeLoginAccountBlock(user.loginAccountId, next, reason); close(); router.refresh(); }
    catch (failure) { setError(failure instanceof Error ? failure.message : t("Ошибка операции")); }
    finally { setPending(false); }
  }
  const actionable = panel.create || ["users", "documents", "payments", "sessions", "risk"].includes(config.endpoint);
  const terminal = !panel.create && isOperationReadOnly(config.endpoint, row);
  return <dialog className="ops-dialog" ref={node => { if (node && !node.open) node.showModal(); }} onCancel={event => { if (pending) event.preventDefault(); else close(); }}>
    <div className="ops-dialog__header"><h2>{t(panel.create ? "Новая запись" : "Карточка записи")}</h2><button className="button button--ghost" type="button" autoFocus onClick={close} disabled={pending} aria-label={t("Закрыть")}><Icon name="x" width={20} height={20} /></button></div>
    {user ? <><ClientIdentity user={user} /><dl className="ops-detail-grid">{[
      ["Баланс", formatVusdFromAtoms(user.balanceAtoms, false, locale)], ["Equity", formatVusdFromAtoms(user.equityAtoms, false, locale)],
      ["Всего депозитов", formatVusdFromAtoms(user.totalDepositsAtoms, false, locale)], ["Всего выводов", formatVusdFromAtoms(user.totalWithdrawalsAtoms, false, locale)],
      ["Последний депозит", user.lastDepositAtoms == null ? "—" : formatVusdFromAtoms(user.lastDepositAtoms, false, locale)], ["Дата депозита", user.lastDepositAt ? <LocalDateTime key="deposit" value={user.lastDepositAt} /> : "—"],
      ["Последний вывод", user.lastWithdrawalAtoms == null ? "—" : formatVusdFromAtoms(user.lastWithdrawalAtoms, false, locale)], ["Дата вывода", user.lastWithdrawalAt ? <LocalDateTime key="withdrawal" value={user.lastWithdrawalAt} /> : "—"],
    ].map(([label, value], i) => <div key={i}><dt>{t(String(label))}</dt><dd>{value}</dd></div>)}</dl></> : null}
    {config.endpoint === "documents" && row?.id ? <a className="button button--secondary" href={`/api/admin/clients/documents/${row.id}/file`}>{t("Скачать документ")}</a> : null}
    {row?.reviewReason || row?.reason ? <p className="ops-notice">{String(row.reviewReason ?? row.reason)}</p> : null}
    {row?.evidence ? <p className="ops-evidence">{String(row.evidence)}</p> : null}
    {isSuperAdmin && user?.loginAccountId && typeof user.loginAccountBlocked === "boolean" && <details>
      <summary>{t("Доступ к учётной записи на всех брендах")}</summary>
      <form className="ops-form" onSubmit={changeLogin}><label className="ops-field"><span>{t("Причина")}</span><input name="reason" minLength={5} maxLength={500} required /></label>
        <button type="submit" className="button button--secondary" disabled={mockMode || pending}>{t(user.loginAccountBlocked ? "Восстановить вход на всех брендах" : "Заблокировать вход на всех брендах")}</button>
      </form></details>}
    {canWrite && <form className="ops-form" onSubmit={submit}><fieldset disabled={pending || mockMode || terminal}>
      {panel.create ? input("userId", "ID пользователя") : null}
      {panel.create && config.create === "document" ? <>{select("type", "Тип документа", documentTypes)}{input("number", "Номер документа", "", true, "text", 80)}{input("country", "Код страны", "", true, "text", 2)}{input("expiresAt", "Срок действия", "", false, "date")}<label className="ops-field"><span>{t("Документ: PDF, PNG, JPEG · до 5 МБ")}</span><input type="file" name="file" accept="application/pdf,image/png,image/jpeg" required /></label></> : null}
      {panel.create && config.create === "payment" ? <>{input("amount", "Сумма VUSD")}{input("method", "Метод", "", true, "text", 60)}{input("paymentAccount", "Платёжный счёт")}<p className="ops-notice">{t(config.notice!)}</p></> : null}
      {panel.create && config.create === "chat" ? <>{input("subject", "Тема", "", true, "text", 160)}<label className="ops-field"><span>{t("Сообщение")}</span><textarea name="text" required maxLength={4000} rows={5} /></label></> : null}
      {!panel.create && config.endpoint === "users" && user ? <>{input("country", "Код страны", user.country ?? "", false, "text", 2)}{input("phone", "Телефон", user.phone ?? "", false, "tel", 16)}{select("isPartner", "Партнёр", ["false", "true"], String(user.isPartner))}{input("note", "Примечание", user.note ?? "", false, "text", 1000)}
        <label className="ops-field"><span>{t("Действие")}</span><select aria-label={t("Действие")} name="action"><option value="details">{t("Сохранить данные")}</option><option value={user.status === "blocked" ? "unblock" : "block"}>{t(user.status === "blocked" ? "Разблокировать" : "Блокировать")}</option></select></label></> : null}
      {!panel.create && config.endpoint === "documents" && !terminal ? select("status", "Решение", ["Approved", "Rejected", "ResubmissionRequired"]) : null}
      {!panel.create && config.endpoint === "payments" && !terminal ? select("status", "Решение", ["Rejected", "Cancelled"]) : null}
      {!panel.create && config.endpoint === "risk" ? select("status", "Решение", ["Reviewed", "Dismissed", "Open"]) : null}
      {actionable && !terminal && !(panel.create && ["document", "chat"].includes(config.create ?? "")) ? <label className="ops-field"><span>{t("Причина")}</span><textarea name="reason" required minLength={5} maxLength={500} rows={3} /></label> : null}
      {actionable && !terminal ? <button type="submit" className="button button--primary">{t(pending ? "Сохранение…" : config.endpoint === "sessions" ? "Отозвать сессию" : "Сохранить")}</button> : null}
    </fieldset>{error ? <p className="inline-feedback inline-feedback--error" role="alert">{t(error)}</p> : null}</form>}
  </dialog>;
}

function RiskRuleEditor({ rule, mockMode, canManage }: { rule: RiskRule; mockMode: boolean; canManage: boolean }) {
  const { t } = useAdminI18n(); const router = useRouter(); const [pending, setPending] = useState(false); const [feedback, setFeedback] = useState("");
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); const form = new FormData(event.currentTarget); setPending(true); setFeedback("");
    try { await clientOperation(`risk/rules/${rule.code}`, { threshold: Number(form.get("threshold")), enabled: form.get("enabled") === "on", severity: form.get("severity"), revision: rule.revision, reason: form.get("reason") }, "PUT"); setFeedback(t("Сохранено")); router.refresh(); }
    catch (e) { setFeedback(e instanceof Error ? e.message : t("Ошибка операции")); } finally { setPending(false); }
  }
  if (!canManage) return <div className="ops-rule"><strong>{t(riskNames[rule.code] ?? rule.code)}</strong><span>{t(rule.enabled ? "Включено" : "Выключено")} · {t("Порог")} {rule.threshold} · {t(statusNames[rule.severity])}</span></div>;
  return <form className="ops-rule" onSubmit={submit}><strong>{t(riskNames[rule.code] ?? rule.code)}</strong><fieldset disabled={pending || mockMode}>
    <label><input name="enabled" type="checkbox" defaultChecked={rule.enabled} /> {t("Включено")}</label><label className="ops-field"><span>{t("Порог")}</span><input name="threshold" type="number" min={1} max={1000000000000} step={1} defaultValue={rule.threshold} required /></label>
    <label className="ops-field"><span>{t("Важность")}</span><select aria-label={t("Важность")} name="severity" defaultValue={rule.severity}>{["Low", "Medium", "High", "Critical"].map(s => <option value={s} key={s}>{t(statusNames[s])}</option>)}</select></label>
    <label className="ops-field"><span>{t("Причина")}</span><input name="reason" minLength={5} maxLength={500} required /></label><button className="button button--secondary" type="submit">{t("Сохранить")}</button></fieldset>
    {feedback ? <p role="status">{t(feedback)}</p> : null}</form>;
}
