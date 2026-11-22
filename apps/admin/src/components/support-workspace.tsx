"use client";
import Link from "next/link";
import { useAdminSession } from "./admin-shell";
import { hasPermission } from "@/lib/auth-api";
import { useRouter } from "next/navigation";
import { useRef, useState, type FormEvent } from "react";
import { useAdminI18n } from "@/i18n/provider";
import { clientOperation, readClientOperation } from "@/lib/admin-client-api";
import { refreshChatHistory, statusNames, type ChatDetail } from "@/lib/client-operations";
import { LocalDateTime } from "./local-date-time";
import { PageHeader } from "./ui";
export function SupportWorkspace({ data, mockMode }: { data: ChatDetail; mockMode: boolean }) {
  const canManage = hasPermission(useAdminSession(), "support.manage");
  const { t } = useAdminI18n(); const router = useRouter(); const [pending, setPending] = useState(false); const [error, setError] = useState("");
  const [history, setHistory] = useState(() => ({ snapshot: data, messages: data.messages, next: data.next }));
  const requestKey = useRef<string | null>(null);
  if (history.snapshot !== data) setHistory({ snapshot: data, ...refreshChatHistory(history, data) });
  const { messages, next } = history;
  async function send(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); const form = event.currentTarget; const text = String(new FormData(form).get("text")); requestKey.current ??= crypto.randomUUID(); setPending(true); setError("");
    try { await clientOperation(`support/${data.conversation.id}/messages`, { text, idempotencyKey: requestKey.current }); requestKey.current = null; form.reset(); router.refresh(); }
    catch (e) { setError(e instanceof Error ? e.message : t("Ошибка операции")); } finally { setPending(false); }
  }
  async function closeChat(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); const reason = new FormData(event.currentTarget).get("reason"); setPending(true); setError("");
    try { await clientOperation(`support/${data.conversation.id}/close`, { reason, revision: data.conversation.revision, status: "Closed" }); router.refresh(); }
    catch (e) { setError(e instanceof Error ? e.message : t("Ошибка операции")); } finally { setPending(false); }
  }
  async function loadOlder() {
    if (!next) return; const cursor = next; setPending(true); setError("");
    try {
      const page = await readClientOperation<ChatDetail>(`support/${data.conversation.id}?before=${cursor}`);
      setHistory(current => current.next === cursor
        ? { ...current, messages: [...page.messages, ...current.messages], next: page.next } : current);
    }
    catch (e) { setError(e instanceof Error ? e.message : t("Ошибка операции")); } finally { setPending(false); }
  }
  return <div className="page-stack"><PageHeader eyebrow={t("Поддержка")} title={data.conversation.subject} description={t(statusNames[data.conversation.status])} actions={<div className="ops-actions"><Link className="button button--secondary" href="/users/support/active">{t("Активные чаты")}</Link><button className="button button--secondary" type="button" onClick={() => router.refresh()}>{t("Обновить")}</button></div>} />
    <section className="panel ops-chat"><Link className="text-link" href={`/users?userId=${data.conversation.userId}`}>{t("Карточка пользователя")}</Link>{next ? <button type="button" className="button button--secondary" onClick={() => void loadOlder()} disabled={pending}>{t("Загрузить предыдущие сообщения")}</button> : null}
      <div className="ops-chat__messages" role="log" aria-label={t("Сообщения")}>{messages.map(message => <article className={`ops-message ${message.isOperator ? "ops-message--operator" : ""}`} key={message.id}><header><strong>{t(message.isOperator ? "Оператор" : "Пользователь")}</strong><LocalDateTime value={message.createdAt} /></header><p>{message.text}</p></article>)}</div>
      {data.conversation.status !== "Closed" ? canManage && <><form className="ops-form" onSubmit={send}><label className="ops-field"><span>{t("Ответ клиенту")}</span><textarea name="text" required maxLength={4000} rows={4} disabled={pending || mockMode} onChange={() => { requestKey.current = null; }} /></label><button className="button button--primary" disabled={pending || mockMode}>{t("Отправить")}</button></form><details className="ops-chat__close"><summary>{t("Завершить чат")}</summary><form className="ops-form" onSubmit={closeChat}><label className="ops-field"><span>{t("Причина")}</span><input name="reason" required minLength={5} maxLength={500} /></label><button className="button button--secondary" disabled={pending || mockMode}>{t("Завершить чат")}</button></form></details></> : <p className="ops-notice">{t("Чат завершён")}</p>}
      {error ? <p role="alert" className="inline-feedback inline-feedback--error">{t(error)}</p> : null}</section></div>;
}
