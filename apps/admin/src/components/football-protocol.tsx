"use client";

import { useRef, useState, useSyncExternalStore, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import { useAdminI18n } from "@/i18n/provider";
import { confirmFootballProtocol, proposeFootballProtocol } from "@/lib/admin-client-api";
import type { FootballProtocolView } from "@/lib/admin-types";
import { isPublicSourceUrl } from "@/lib/source-url";
import { LocalDateTime } from "./local-date-time";

const demoProposals = new Map<string, FootballProtocolView>();
const demoListeners = new Set<() => void>();
function subscribeDemo(listener: () => void) {
  demoListeners.add(listener);
  return () => { demoListeners.delete(listener); };
}

export function FootballProtocol({ initial, adminId, mockMode }: { initial: FootballProtocolView; adminId: string; mockMode: boolean }) {
  const { t } = useAdminI18n();
  const router = useRouter();
  const [liveResult, setLiveResult] = useState(initial);
  const demoResult = useSyncExternalStore(subscribeDemo, () => demoProposals.get(initial.matchId) ?? initial, () => initial);
  const result = mockMode ? demoResult : liveResult;
  function setResult(updated: FootballProtocolView) {
    if (!mockMode) { setLiveResult(updated); return; }
    demoProposals.set(updated.matchId, updated);
    for (const listener of demoListeners) listener();
  }
  const [previous, setPrevious] = useState(initial);
  if (initial !== previous) { setPrevious(initial); setLiveResult(initial); }
  const [amend, setAmend] = useState(false);
  const [pending, setPending] = useState(false);
  const busy = useRef(false);
  const [feedback, setFeedback] = useState("");
  const own = result.proposedBy === adminId;
  const source = result.sourceUrl;
  const reviewingIncident = result.canPropose && Boolean(result.incidentId);
  const showForm = result.canPropose && (result.confirmedBy ? reviewingIncident : !result.proposalId || amend);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy.current || !showForm) return;
    const form = new FormData(event.currentTarget);
    const homeScore = Number(form.get("home")), awayScore = Number(form.get("away"));
    const sourceUrl = String(form.get("source") ?? "").trim();
    if (![homeScore, awayScore].every(value => Number.isInteger(value) && value >= 0 && value <= 99) ||
      !isPublicSourceUrl(sourceUrl) || new URL(sourceUrl).protocol !== "https:" || sourceUrl.length > 500) {
      setFeedback(t("Укажите счёт и HTTPS-ссылку на официальный протокол."));
      return;
    }
    busy.current = true; setPending(true); setFeedback("");
    try {
      const unchanged = !result.confirmedBy && result.homeScore === homeScore && result.awayScore === awayScore && result.sourceUrl === sourceUrl;
      const { proposalId } = mockMode ? { proposalId: unchanged && result.proposalId ? result.proposalId : crypto.randomUUID() } :
        await proposeFootballProtocol(result.matchId, { homeScore, awayScore, sourceUrl, incidentId: result.incidentId });
      setResult({ ...result, homeScore, awayScore, sourceUrl, proposalId,
        proposedBy: proposalId === result.proposalId ? result.proposedBy : adminId,
        confirmedBy: proposalId === result.proposalId ? result.confirmedBy : null });
      setAmend(false);
      if (!mockMode) router.refresh();
    } catch (error) {
      setFeedback(t(error instanceof Error ? error.message : "Ошибка операции"));
      if (!mockMode) router.refresh();
    } finally { busy.current = false; setPending(false); }
  }

  async function confirm() {
    if (busy.current || own || !result.canPropose || !result.proposalId || result.confirmedBy) return;
    busy.current = true; setPending(true); setFeedback("");
    try {
      if (!mockMode) await confirmFootballProtocol(result.matchId, result.proposalId);
      setResult({ ...result, confirmedBy: adminId, canPropose: false });
      setAmend(false);
      if (!mockMode) router.refresh();
    } catch (error) {
      setFeedback(t(error instanceof Error ? error.message : "Ошибка операции"));
      if (!mockMode) router.refresh();
    } finally { busy.current = false; setPending(false); }
  }

  return <section className="panel" aria-labelledby="football-protocol-heading">
    <div className="panel__header"><div><h2 id="football-protocol-heading">{t("Официальный протокол матча")}</h2>
      <p>{t("Укажите счёт за 90 минут с компенсированным временем. Дополнительное время и серия пенальти исключены. Два разных администратора подтверждают один результат для всех трёх рынков.")}</p>
    </div></div>
    <div className="ops-form"><strong>{result.homeTeam} — {result.awayTeam}</strong><LocalDateTime value={result.commenceTime} />
      {result.reviewsPriorResult && result.canPropose && <p>{t("По этому матчу уже зафиксирован результат. После подтверждения пересмотра для неоплаченных рынков начнётся новый пятиминутный срок оспаривания. По оплаченным рынкам казначейство доплатит участникам положительную разницу.")}</p>}
      {reviewingIncident && <p>{t("Пересмотр по открытому инциденту {id}", { id: result.incidentId ?? "" })}</p>}
      {result.proposalId && <div><strong>{result.homeScore} : {result.awayScore}</strong>{" "}
        {isPublicSourceUrl(source) && <a href={source} target="_blank" rel="noreferrer">{t("Открыть источник")}</a>}
        <p>{t(result.confirmedBy ? "Протокол подтверждён для трёх рынков." : own ? "Ожидает подтверждения другого администратора." : "Сверьте счёт с официальным протоколом перед подтверждением.")}</p>
      </div>}
      {showForm ? <form className="ops-form" key={result.incidentId ?? result.proposalId ?? result.matchId} onSubmit={submit}><fieldset disabled={pending}>
        <label className="ops-field"><span>{result.homeTeam}</span><input name="home" type="number" min={0} max={99} step={1} defaultValue={result.homeScore ?? ""} required /></label>
        <label className="ops-field"><span>{result.awayTeam}</span><input name="away" type="number" min={0} max={99} step={1} defaultValue={result.awayScore ?? ""} required /></label>
        <label className="ops-field"><span>{t("URL официального протокола")}</span><input name="source" type="url" maxLength={500} defaultValue={source ?? ""} required /></label>
        <button type="submit" className="button button--primary">{t(reviewingIncident ? "Предложить пересмотр результата" : "Предложить результат")}</button>
        {amend && <button className="button button--ghost" type="button" onClick={() => setAmend(false)}>{t("Отмена")}</button>}
      </fieldset></form> : result.canPropose && !result.confirmedBy ? <div className="ops-actions">
        {!own && <button type="button" className="button button--primary" disabled={pending} onClick={() => void confirm()}>{t("Подтвердить результат трёх рынков")}</button>}
        <button type="button" className="button button--secondary" disabled={pending} onClick={() => setAmend(true)}>{t("Исправить предложение")}</button>
      </div> : !result.proposalId && <p>{t(result.reviewsPriorResult ? "Пересмотр результата по официальному протоколу для этого матча сейчас недоступен." : "Ручная проверка доступна после окончания периода наблюдения, если все три рынка закрыты и результат требует подтверждения.")}</p>}
      {feedback && <p role="alert">{feedback}</p>}
    </div>
  </section>;
}
