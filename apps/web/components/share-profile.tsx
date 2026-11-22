"use client";

import { useState } from "react";
import { Share2 } from "lucide-react";
import { useI18n } from "./i18n-provider";

export function ShareProfile() {
  const { t } = useI18n();
  const [feedback, setFeedback] = useState("");
  async function share() {
    const url = window.location.href;
    try {
      if (navigator.share) await navigator.share({ url, title: document.title });
      else {
        await navigator.clipboard.writeText(url);
        setFeedback(t("Ссылка скопирована", "Link copied"));
      }
    } catch (error) {
      if (!(error instanceof DOMException && error.name === "AbortError")) setFeedback(url);
    }
  }
  return <div><button className="button button-ghost" type="button" onClick={() => void share()}>
    <Share2 size={17} /> {t("Поделиться", "Share")}
  </button><span role="status">{feedback}</span></div>;
}
