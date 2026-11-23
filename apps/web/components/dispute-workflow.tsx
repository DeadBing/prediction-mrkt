"use client";

import { SiteLink as Link } from "@/components/site-link";
import { useCallback, useEffect, useRef, useState } from "react";
import { AlertTriangle, LoaderCircle, ShieldCheck } from "lucide-react";
import {
  BrowserApiError,
  getAccountDisputes,
  getDisputeEligibility,
  submitMarketDispute,
  type AccountDisputeSummary,
  type DisputeEligibilityResponse,
} from "@/lib/browser-api";
import { usePrivateRealtime } from "@/lib/realtime";
import { useI18n } from "./i18n-provider";

const statusCopy = (status: AccountDisputeSummary["status"], t: (ru: string, en: string) => string) => ({
  PendingReview: t("Спор ожидает проверки. Выплата приостановлена.", "The dispute is awaiting review. Payout is paused."),
  Accepted: t("Спор принят. Выплата приостановлена до нового решения.", "The dispute was accepted. Payout is paused until a new decision."),
  Rejected: t("Спор отклонён администратором.", "The dispute was rejected by an administrator."),
  Resolved: t("Спор закрыт новым подтверждённым решением.", "The dispute was resolved by a newly confirmed decision."),
})[status];

const formatAtoms = (atoms: number, locale: string) => `${(atoms / 10_000).toLocaleString(locale, { maximumFractionDigits: 4 })} VUSD`;

const ineligibilityCopy = (reason: string | null | undefined, t: (ru: string, en: string) => string) => ({
  challenge_window_closed: t("Окно подачи спора закрыто.", "The dispute window has closed."),
  positive_position_required: t("Подать спор может только участник с положительной позицией на момент закрытия.", "Only a participant with a positive position at close may submit a dispute."),
  dispute_already_submitted: t("Вы уже подали спор по этому событию.", "You have already submitted a dispute for this event."),
  insufficient_bond_balance: t("Недостаточно доступного VUSD для залога спора.", "Insufficient available VUSD for the dispute bond."),
  user_blocked: t("Заблокированная учётная запись не может подать спор.", "A blocked account cannot submit a dispute."),
  market_not_resolving: t("Сейчас результат этого рынка нельзя оспорить.", "This market result cannot be disputed now."),
}[reason ?? ""] ?? t("Для этой учётной записи спор сейчас недоступен.", "A dispute is not currently available for this account."));

export function DisputeWorkflow({ marketId, enabled }: { marketId: string; enabled: boolean }) {
  const { localeTag, t } = useI18n();
  const [eligibility, setEligibility] = useState<DisputeEligibilityResponse | null>(null);
  const [dispute, setDispute] = useState<AccountDisputeSummary | null>(null);
  const [reason, setReason] = useState("");
  const [state, setState] = useState<"idle" | "loading" | "submitting" | "anonymous" | "error">(enabled ? "loading" : "idle");
  const [message, setMessage] = useState<string | null>(null);
  const clientRequest = useRef<{ id: string; reason: string } | null>(null);
  const refreshGeneration = useRef(0);

  const refreshWorkflow = useCallback(async () => {
    if (!enabled) return;
    const generation = ++refreshGeneration.current;
    try {
      const result = await getDisputeEligibility(marketId);
      if (generation !== refreshGeneration.current) return;
      setEligibility(result);
      if (result.existingDisputeId) {
        const disputes = await getAccountDisputes();
        if (generation !== refreshGeneration.current) return;
        setDispute(disputes.find((item) => item.id === result.existingDisputeId) ?? null);
      } else {
        setDispute(null);
      }
      setState("idle");
    } catch (error: unknown) {
      if (generation !== refreshGeneration.current) return;
      if (error instanceof BrowserApiError && error.status === 401) setState("anonymous");
      else {
        setMessage(error instanceof Error ? error.message : t("Не удалось проверить право на спор.", "Could not check dispute eligibility."));
        setState("error");
      }
    }
  }, [enabled, marketId, t]);

  useEffect(() => {
    const timer = window.setTimeout(() => void refreshWorkflow(), 0);
    return () => {
      window.clearTimeout(timer);
      refreshGeneration.current += 1;
    };
  }, [refreshWorkflow]);

  usePrivateRealtime(enabled && state !== "anonymous", refreshWorkflow);

  if (!enabled) return null;
  if (state === "loading") return <div className="dispute-workflow dispute-workflow--loading" role="status" aria-live="polite"><LoaderCircle size={15} /> {t("Проверяем право на спор…", "Checking dispute eligibility…")}</div>;
  if (state === "anonymous") return <div className="dispute-workflow"><ShieldCheck size={16} /><span>{t("Участник с позицией может оспорить результат в течение окна проверки.", "A participant with a position may dispute the result during the review window.")} <Link href="/login">{t("Войти", "Sign in")}</Link></span></div>;
  if (state === "error") return <div className="dispute-workflow dispute-workflow--error" role="alert"><AlertTriangle size={16} /><span>{message}</span></div>;
  if (dispute) return <div className={`dispute-workflow dispute-workflow--${dispute.status.toLowerCase()}`} role="status" aria-live="polite"><ShieldCheck size={16} /><span><strong>{statusCopy(dispute.status, t)}</strong>{dispute.bondStatus === "AwaitingDeposit" && <small>{t("Спор зарегистрирован. Залог будет зарезервирован после восстановления платформы.", "The dispute is recorded. The bond will be reserved when the platform recovers.")}</small>}{dispute.decision?.reason ? <small>{dispute.decision.reason}</small> : null}</span></div>;
  if (!eligibility?.isEligible || !eligibility.resolutionId) return eligibility
    ? <div className="dispute-workflow" role="status" aria-live="polite"><ShieldCheck size={16} /><span>{ineligibilityCopy(eligibility.ineligibilityReason, t)}</span></div>
    : null;
  const resolutionId = eligibility.resolutionId;

  const submit = async () => {
    const normalizedReason = reason.trim();
    if (normalizedReason.length < 5 || [...normalizedReason].filter((character) => /[\p{L}\p{N}]/u.test(character)).length < 3) {
      setMessage(t("Опишите содержательное основание спора (минимум 5 символов и 3 буквы или цифры).", "Provide a meaningful basis for the dispute (at least 5 characters and 3 letters or digits)."));
      return;
    }
    setState("submitting");
    setMessage(null);
    if (clientRequest.current?.reason !== normalizedReason)
      clientRequest.current = { id: crypto.randomUUID(), reason: normalizedReason };
    try {
      const result = await submitMarketDispute(marketId, {
        resolutionId,
        clientRequestId: clientRequest.current.id,
        reason: normalizedReason,
      });
      clientRequest.current = null;
      setDispute(result);
      setReason("");
      setState("idle");
    } catch (error) {
      if (error instanceof BrowserApiError && error.code === "dispute_already_submitted") {
        try {
          const disputes = await getAccountDisputes();
          const existing = disputes.find((item) => item.marketId === marketId);
          if (existing) {
            clientRequest.current = null;
            setDispute(existing);
            setState("idle");
            return;
          }
        } catch {
          // Preserve the original, actionable submission error below.
        }
      }
      setMessage(error instanceof Error ? error.message : t("Не удалось отправить спор.", "Could not submit the dispute."));
      setState("idle");
    }
  };

  return <div className="dispute-workflow dispute-workflow--eligible">
    <div><ShieldCheck size={17} /><span><strong>{t("Оспорить предварительный результат", "Dispute the preliminary result")}</strong><small>{t("Bond будет зарезервирован до решения администратора:", "A bond will be reserved until an administrator decides:")} {formatAtoms(eligibility.bondAtoms, localeTag)} · {t("доступно", "available")} {formatAtoms(eligibility.availableAtoms, localeTag)}</small></span></div>
    <label><span>{t("Основание спора", "Basis for dispute")}</span><textarea rows={3} minLength={5} maxLength={2_000} value={reason} onChange={(event) => setReason(event.target.value)} placeholder={t("Укажите проверяемый факт и источник.", "State the verifiable fact and source.")} /></label>
    {message ? <p role="alert">{message}</p> : null}
    <button className="button button-primary" type="button" disabled={state === "submitting"} onClick={() => void submit()}>{state === "submitting" ? t("Отправляем…", "Submitting…") : t("Подать спор", "Submit dispute")}</button>
  </div>;
}
