"use client";

import { useState } from "react";
import { useAdminI18n } from "@/i18n/provider";
import {
  AdminClientApiError,
  confirmNaturalEarthquakeResolution,
  confirmNaturalWeatherResolution,
  previewNaturalEarthquakeResolution,
  previewNaturalWeatherResolution,
} from "@/lib/admin-client-api";
import type { NaturalEarthquakeOccurrence, NaturalWeatherOccurrence } from "@/lib/admin-types";

type Family = "earthquake" | "weather";

const parseDecimal = (value: string): number | null => {
  const trimmed = value.trim();
  if (!trimmed) return null;
  const parsed = Number(trimmed);
  return Number.isFinite(parsed) ? parsed : null;
};

const parseCount = (value: string): number | null => {
  const parsed = parseDecimal(value);
  return parsed === null || !Number.isInteger(parsed) ? null : parsed;
};

export function NaturalStallIntervention({
  family,
  occurrence,
  mockMode,
}: {
  family: Family;
  occurrence: NaturalEarthquakeOccurrence | NaturalWeatherOccurrence;
  mockMode: boolean;
}) {
  const { t } = useAdminI18n();
  const earthquake = family === "earthquake" ? occurrence as NaturalEarthquakeOccurrence : null;
  const weather = family === "weather" ? occurrence as NaturalWeatherOccurrence : null;
  const needsObservation = earthquake
    ? earthquake.observedMaximumMagnitude === null || earthquake.observedCount === null
    : weather!.actualMaximumCelsius === null || weather!.actualMinimumCelsius === null;
  const [firstYes, setFirstYes] = useState(true);
  const [secondYes, setSecondYes] = useState(true);
  const [reason, setReason] = useState("");
  const [firstObservation, setFirstObservation] = useState("");
  const [secondObservation, setSecondObservation] = useState("");
  const [pending, setPending] = useState<"preview" | "confirm" | null>(null);
  const [feedback, setFeedback] = useState<{ tone: "success" | "error"; text: string } | null>(null);

  if (occurrence.status !== "Stalled") return null;

  const submit = async (action: "preview" | "confirm") => {
    if (mockMode) {
      setFeedback({ tone: "error", text: t("В mock-режиме вмешательство недоступно.") });
      return;
    }
    setPending(action);
    setFeedback(null);
    try {
      if (action === "preview" && earthquake) {
        const observedMaximumMagnitude = needsObservation ? parseDecimal(firstObservation) : null;
        const observedCount = needsObservation ? parseCount(secondObservation) : null;
        if (needsObservation && (observedMaximumMagnitude === null || observedCount === null)) {
          setFeedback({
            tone: "error",
            text: t("Укажите оба наблюдаемых значения. Пустое поле не считается нулём."),
          });
          return;
        }
        await previewNaturalEarthquakeResolution(earthquake.id, {
          magnitudeYes: firstYes,
          countYes: secondYes,
          reason,
          evidenceJson: "{}",
          observedMaximumMagnitude,
          observedCount,
        });
        setFeedback({ tone: "success", text: t("Предложение сохранено. Подтвердить должен другой администратор.") });
      } else if (action === "preview" && weather) {
        const actualMaximumCelsius = needsObservation ? parseDecimal(firstObservation) : null;
        const actualMinimumCelsius = needsObservation ? parseDecimal(secondObservation) : null;
        if (needsObservation && (actualMaximumCelsius === null || actualMinimumCelsius === null)) {
          setFeedback({
            tone: "error",
            text: t("Укажите оба наблюдаемых значения. Пустое поле не считается нулём."),
          });
          return;
        }
        await previewNaturalWeatherResolution(weather.id, {
          maximumYes: firstYes,
          minimumYes: secondYes,
          reason,
          evidenceJson: "{}",
          actualMaximumCelsius,
          actualMinimumCelsius,
        });
        setFeedback({ tone: "success", text: t("Предложение сохранено. Подтвердить должен другой администратор.") });
      } else if (earthquake) {
        await confirmNaturalEarthquakeResolution(earthquake.id);
        setFeedback({ tone: "success", text: t("Обе стороны события переведены в Resolving.") });
      } else if (weather) {
        await confirmNaturalWeatherResolution(weather.id);
        setFeedback({ tone: "success", text: t("Обе стороны события переведены в Resolving.") });
      }
    } catch (error) {
      setFeedback({
        tone: "error",
        text: error instanceof AdminClientApiError ? error.message : t("Не удалось выполнить запрос к API"),
      });
    } finally {
      setPending(null);
    }
  };

  return (
    <div className="natural-stall">
      <strong>{t("Решение администратора")}</strong>
      <div className="natural-stall__choices">
        <label>
          <input type="checkbox" checked={firstYes} onChange={(event) => setFirstYes(event.target.checked)} />
          {t(earthquake ? (firstYes ? "Магнитуда — Да" : "Магнитуда — Нет") : (firstYes ? "Максимум — Да" : "Максимум — Нет"))}
        </label>
        <label>
          <input type="checkbox" checked={secondYes} onChange={(event) => setSecondYes(event.target.checked)} />
          {t(earthquake ? (secondYes ? "Количество — Да" : "Количество — Нет") : (secondYes ? "Минимум — Да" : "Минимум — Нет"))}
        </label>
      </div>
      {needsObservation ? (
        <div className="natural-stall__choices">
          <input
            value={firstObservation}
            onChange={(event) => setFirstObservation(event.target.value)}
            placeholder={t(earthquake ? "Наблюдаемая магнитуда" : "Фактический максимум, °C")}
          />
          <input
            value={secondObservation}
            onChange={(event) => setSecondObservation(event.target.value)}
            placeholder={t(earthquake ? "Наблюдаемое число событий" : "Фактический минимум, °C")}
          />
        </div>
      ) : null}
      <textarea value={reason} onChange={(event) => setReason(event.target.value)} rows={2} />
      <div className="natural-stall__actions">
        <button type="button" className="button button--secondary" disabled={pending !== null} onClick={() => void submit("preview")}>
          {t("Предложить решение для обеих сторон")}
        </button>
        <button type="button" className="button" disabled={pending !== null} onClick={() => void submit("confirm")}>
          {t("Подтвердить решение другого администратора")}
        </button>
      </div>
      {feedback ? <small className={feedback.tone === "error" ? "natural-error" : "muted-value"}>{feedback.text}</small> : null}
    </div>
  );
}
