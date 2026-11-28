"use client";

import { useRouter } from "next/navigation";
import { useRef, useState, type FormEvent } from "react";
import { useAdminI18n } from "@/i18n/provider";
import { confirmGroupReview, proposeGroupReview } from "@/lib/admin-client-api";
import type { GroupReviewView } from "@/lib/admin-types";
import { isPublicSourceUrl } from "@/lib/source-url";

export function GroupResolutionReview({ marketId, view, adminId }: { marketId: string; view: GroupReviewView; adminId: string }) {
  const { t } = useAdminI18n();
  const router = useRouter();
  const busy = useRef(false);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState("");
  const [editing, setEditing] = useState(false);
  const proposal = view.proposal;
  const economic = view.family === "economic";
  const facts = proposal ? JSON.parse(proposal.factsJson) : null;
  const showForm = view.canPropose && (!proposal || editing);
  const own = proposal?.proposedBy === adminId;

  async function run(action: () => Promise<unknown>) {
    if (busy.current) return;
    busy.current = true;
    setPending(true);
    setError("");
    try { await action(); setEditing(false); }
    catch (e) { setError(t(e instanceof Error ? e.message : "Ошибка операции")); }
    finally { router.refresh(); busy.current = false; setPending(false); }
  }
  function propose(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    void run(() => proposeGroupReview(marketId, { reason: String(data.get("reason")),
      ...(economic ? { actual: String(data.get("actual")), sourceUrl: String(data.get("source")), incidentId: view.incidentId } : {}) }));
  }
  return <section className="panel" aria-labelledby="group-review-heading">
    <div className="panel__header"><h2 id="group-review-heading">{t("Пересмотр результата группы")}</h2></div>
    <div className="ops-form">
      <p>{t(economic ? "Укажите исправленное значение из официальной публикации. Все три исхода рассчитываются по исходному предыдущему значению и допуску." :
        "Сверьте раннее определение с итоговым каталогом. При предложении и подтверждении система повторно проверяет весь период для обоих рынков.")}</p>
      {proposal && facts && <>
        <strong>{proposal.reason}</strong>
        {economic ? <p>{t("Факт {actual}, предыдущее {previous}, допуск {epsilon}.", { actual: facts.Actual, previous: facts.Previous, epsilon: facts.Epsilon })}{" "}
          {t(facts.Winner === "Increase" ? "Рост" : facts.Winner === "Decrease" ? "Снижение" : "Без изменений")}</p> :
          <p>{t("Максимальная магнитуда {m} при пороге {threshold}. Событий {n} при пороге {count}.",
            { m: facts.ObservedMaximumMagnitude, threshold: facts.CalculatedMagnitude, n: facts.ObservedCount, count: facts.CalculatedCount })}</p>}
        {isPublicSourceUrl(proposal.sourceUrl) && <a href={proposal.sourceUrl} target="_blank" rel="noreferrer">{t("Открыть источник")}</a>}
        <details><summary>{t("Данные для сверки")}</summary><pre style={{ whiteSpace: "pre-wrap", overflowWrap: "anywhere" }}>{JSON.stringify(facts, null, 2)}</pre></details>
        {proposal.confirmedAt ? <strong>{t("Решение подтверждено для всей группы.")}</strong> :
          own && <p>{t("Ожидает подтверждения другого администратора.")}</p>}
      </>}
      {showForm && <form className="ops-form" onSubmit={propose}><fieldset disabled={pending}>
        {economic && <>
          <label className="ops-field">{t("Исправленное фактическое значение")}<input name="actual" inputMode="decimal" maxLength={40} defaultValue={facts?.Actual ?? ""} required /></label>
          <label className="ops-field">{t("Ссылка на официальную публикацию")}<input name="source" type="url" pattern="https://.+" maxLength={1000} defaultValue={proposal?.sourceUrl ?? ""} required /></label>
        </>}
        <label className="ops-field">{t("Основание пересмотра")}<textarea name="reason" maxLength={500} defaultValue={proposal?.reason ?? ""} required /></label>
        <button className="button button--primary" type="submit">{t("Предложить пересмотр результата")}</button>
      </fieldset></form>}
      {!showForm && view.canPropose && proposal && !proposal.confirmedAt && <div className="ops-actions">
        {!own && <button type="button" className="button button--primary" disabled={pending}
          onClick={() => void run(() => confirmGroupReview(marketId, proposal.id))}>{t("Подтвердить решение группы")}</button>}
        <button type="button" className="button button--secondary" disabled={pending} onClick={() => setEditing(true)}>{t("Исправить предложение")}</button>
      </div>}
      {error && <p role="alert">{error}</p>}
    </div>
  </section>;
}
