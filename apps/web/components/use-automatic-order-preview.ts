"use client";

import { useEffect, useRef, useState } from "react";
import { BrowserApiError, previewOrder, type OrderExecutionEstimate, type PlaceOrderInput } from "@/lib/browser-api";
import { subscribeSessionChanges } from "@/lib/brand";

type Preview = { key: string; estimate?: OrderExecutionEstimate; error?: string; code?: string; loginRequired?: boolean };

export function useAutomaticOrderPreview(order: PlaceOrderInput | null, revision: string) {
  const [result, setResult] = useState<Preview | null>(null);
  const payload = order ? JSON.stringify(order) : null;
  const scheduleRef = useRef<(() => void) | null>(null);
  useEffect(() => {
    if (!payload) return;
    const request: PlaceOrderInput = JSON.parse(payload);
    const key = payload;
    const controller = new AbortController();
    let timer: number | undefined;
    let inFlight = false;
    let dirty = false;
    function schedule() {
      if (controller.signal.aborted || document.hidden) return;
      dirty = true;
      if (!inFlight && timer === undefined) timer = window.setTimeout(refresh, 250);
    }
    async function refresh() {
      timer = undefined;
      if (document.hidden) return;
      dirty = false;
      inFlight = true;
      try {
        const estimate = await previewOrder(request, controller.signal);
        if (!controller.signal.aborted) setResult({ key, estimate });
      } catch (error) {
        if (!controller.signal.aborted) setResult({
          key, error: error instanceof Error ? error.message : "",
          code: error instanceof BrowserApiError ? error.code : undefined,
          loginRequired: error instanceof BrowserApiError && error.status === 401,
        });
      } finally {
        inFlight = false;
        if (dirty) schedule();
      }
    }
    scheduleRef.current = schedule;
    schedule();
    const poll = window.setInterval(schedule, 20_000);
    const unsubscribe = subscribeSessionChanges(schedule);
    document.addEventListener("visibilitychange", schedule);
    return () => {
      controller.abort(); clearTimeout(timer); clearInterval(poll);
      scheduleRef.current = null;
      unsubscribe();
      document.removeEventListener("visibilitychange", schedule);
    };
  }, [payload]);
  // Book events invalidate the market snapshot, while a changed order invalidates
  // the command. Keep one request running to completion for an unchanged command.
  useEffect(() => { scheduleRef.current?.(); }, [revision]);
  return payload && result?.key === payload ? result : null;
}
