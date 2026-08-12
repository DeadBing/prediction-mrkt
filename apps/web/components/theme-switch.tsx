"use client";

import { Moon, Sun } from "lucide-react";
import { useSyncExternalStore } from "react";
import { applyTheme, getThemeSnapshot, subscribeTheme, type Theme } from "@/lib/theme";
import { useI18n } from "./i18n-provider";

export function ThemeSwitch({ mobile = false, theme }: { mobile?: boolean; theme: Theme }) {
  const { t } = useI18n();
  const selected = useSyncExternalStore(subscribeTheme, getThemeSnapshot, () => theme);

  function select(nextTheme: Theme) {
    if (nextTheme === selected) return;
    applyTheme(nextTheme);
  }

  return (
    <div className={`theme-switch${mobile ? " theme-switch-mobile" : ""}`} role="group" aria-label={t("Тема оформления", "Color theme")}>
      <button
        type="button"
        className={selected === "dark" ? "active" : undefined}
        aria-pressed={selected === "dark"}
        aria-label={t("Тёмная", "Dark")}
        onClick={() => select("dark")}
      >
        <Moon size={14} aria-hidden="true" />
      </button>
      <button
        type="button"
        className={selected === "light" ? "active" : undefined}
        aria-pressed={selected === "light"}
        aria-label={t("Светлая", "Light")}
        onClick={() => select("light")}
      >
        <Sun size={14} aria-hidden="true" />
      </button>
    </div>
  );
}
