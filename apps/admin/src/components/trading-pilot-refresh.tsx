"use client";

import { useEffect, useTransition } from "react";
import { useRouter } from "next/navigation";
import { useAdminI18n } from "@/i18n/provider";
import { Icon } from "./icon";

export function TradingPilotRefresh() {
  const router = useRouter();
  const { t } = useAdminI18n();
  const [pending, startTransition] = useTransition();

  useEffect(() => {
    if (pending) return;
    const refresh = () => {
      if (document.visibilityState === "visible") startTransition(() => router.refresh());
    };
    const timer = window.setInterval(refresh, 30_000);
    document.addEventListener("visibilitychange", refresh);
    return () => {
      window.clearInterval(timer);
      document.removeEventListener("visibilitychange", refresh);
    };
  }, [pending, router]);

  return (
    <button className="button button--secondary" type="button" aria-busy={pending} disabled={pending}
      onClick={() => startTransition(() => router.refresh())}>
      <Icon name="refresh" width={16} height={16} />{t("Обновить")}
    </button>
  );
}
