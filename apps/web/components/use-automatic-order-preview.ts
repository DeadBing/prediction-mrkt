"use client";

import { useEffect, useState } from "react";
import { BrowserApiError, previewOrder, type OrderExecutionEstimate, type PlaceOrderInput } from "@/lib/browser-api";
import { sessionChangedEvent } from "@/lib/brand";

type Preview = { key: string; estimate?: OrderExecutionEstimate; error?: string; code?: string; loginRequired?: boolean };

export function useAutomaticOrderPreview(order: PlaceOrderInput | null, revision: string) {
  const [result, setResult] = useState<Preview | null>(null);
  const payload = order ? JSON.stringify(order) : null;
  const key = payload && JSON.stringify([payload, revision]);
  useEffect(() => {
    if (!payload || !key) return;
    const request: PlaceOrderInput = JSON.parse(payload);
    const controller = new AbortController();
    let version = 0;
    async function refresh() {
      if (!key || document.hidden) return;
      const current = ++version;
      try {
        const estimate = await previewOrder(request, controller.signal);
        if (!controller.signal.aborted && current === version) setResult({ key, estimate });
      } catch (error) {
        if (!controller.signal.aborted && current === version) setResult({
          key, error: error instanceof Error ? error.message : "",
          code: error instanceof BrowserApiError ? error.code : undefined,
          loginRequired: error instanceof BrowserApiError && error.status === 401,
        });
      }
    }
    const timer = window.setTimeout(refresh, 250);
    const poll = window.setInterval(refresh, 20_000);
    window.addEventListener(sessionChangedEvent, refresh);
    document.addEventListener("visibilitychange", refresh);
    return () => {
      controller.abort(); clearTimeout(timer); clearInterval(poll);
      window.removeEventListener(sessionChangedEvent, refresh);
      document.removeEventListener("visibilitychange", refresh);
    };
  }, [key, payload]);
  return key && result?.key === key ? result : null;
}
