"use client";

import { BarChart3, BookOpenCheck, Layers3, ShieldCheck } from "lucide-react";
import { brandName } from "@/lib/brand";
import { useI18n } from "./i18n-provider";

export function AuthScene({ register = false }: { register?: boolean }) {
  const { t } = useI18n();
  return (
    <aside className="auth-scene" aria-label={t(`Как работает ${brandName}`, `How ${brandName} works`)}>
      <div className="auth-scene-orbit orbit-one" /><div className="auth-scene-orbit orbit-two" />
      <div className="auth-scene-content">
        <span className="auth-scene-tag"><ShieldCheck size={15} /> {t("виртуальная торговля", "virtual trading")}</span>
        <h2>{register ? t("Прогноз — это не угадывание. Это позиция, у которой есть цена.", "A forecast is not a guess. It is a position with a price.") : t("Рынок меняется. Хороший прогноз меняется вместе с ним.", "Markets change. A good forecast changes with them.")}</h2>
        <div className="auth-feature-list">
          <div><span><BookOpenCheck size={19} /></span><p><strong>{t("Открытая книга", "Open order book")}</strong>{t("Видно, как формируется каждая цена.", "See how every price is formed.")}</p></div>
          <div><span><Layers3 size={19} /></span><p><strong>{t("Полное обеспечение", "Fully collateralized")}</strong>{t("Покупка резервирует VUSD, продажа — имеющиеся контракты.", "Buying reserves VUSD; selling reserves contracts you own.")}</p></div>
          <div><span><BarChart3 size={19} /></span><p><strong>{t("Проверяемый результат", "Verifiable outcome")}</strong>{t("Итоговая свеча проверяется по опубликованному источнику котировок.", "The final candle is checked against the published quote source.")}</p></div>
        </div>
      </div>
      <div className="auth-quote"><span>57%</span><p>{t("Цена 0,57 VUSD означает текущую оценку рынка около 57%, а не гарантию победы.", "A price of 0.57 VUSD means the market currently estimates about 57%, not a guaranteed win.")}</p></div>
    </aside>
  );
}
