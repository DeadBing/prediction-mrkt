"use client";

import { X } from "lucide-react";
import { useState } from "react";
import { SiteLink as Link } from "@/components/site-link";
import { dismissOnboardingHintCookie } from "@/lib/onboarding-hint";
import { useI18n } from "./i18n-provider";

/** The onboarding steps in one line. Closing it is remembered in a cookie the server reads on the next visit. */
export function OnboardingHint() {
  const { t } = useI18n();
  const [hidden, setHidden] = useState(false);
  if (hidden) return null;

  return (
    <section className="shell onboarding-hint" aria-label={t("Как это работает", "How it works")}>
      <strong className="onboarding-hint-kicker">{t("Впервые здесь?", "New here?")}</strong>
      <ol>
        <li><span aria-hidden="true">1</span>{t("Выберите исход", "Choose an outcome")}</li>
        <li><span aria-hidden="true">2</span>{t("Подтвердите цену", "Confirm the price")}</li>
        <li><span aria-hidden="true">3</span>{t("Дождитесь исполнения", "Wait for execution")}</li>
      </ol>
      <span className="onboarding-hint-payout">{t("1 контракт → 1 VUSD при победе", "1 winning contract → 1 VUSD")}</span>
      <Link href="/how-it-works">{t("Подробнее", "Learn more")}</Link>
      <button
        type="button"
        className="onboarding-hint-close"
        aria-label={t("Скрыть подсказку", "Hide hint")}
        onClick={() => {
          document.cookie = dismissOnboardingHintCookie();
          setHidden(true);
        }}
      >
        <X size={15} aria-hidden="true" />
      </button>
    </section>
  );
}
