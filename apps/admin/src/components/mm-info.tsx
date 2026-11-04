"use client";

import { useEffect, useId, useRef, useState } from "react";
import { useAdminI18n } from "@/i18n/provider";

/** Same hint for hover, keyboard and touch; outside touches do not leave it pinned. */
export function MmInfo({ label, tip }: { label: string; tip: string }) {
  const { t } = useAdminI18n();
  const id = useId();
  const container = useRef<HTMLSpanElement>(null);
  const [open, setOpen] = useState(false);
  const [dismissed, setDismissed] = useState(false);
  useEffect(() => {
    if (!open) return;
    const closeOutside = (event: PointerEvent) => { if (!container.current?.contains(event.target as Node)) { setOpen(false); setDismissed(true); } };
    document.addEventListener("pointerdown", closeOutside);
    return () => document.removeEventListener("pointerdown", closeOutside);
  }, [open]);
  return <span ref={container} className={`mm-info ${open ? "mm-info--open" : ""} ${dismissed ? "mm-info--dismissed" : ""}`} onMouseLeave={() => { setOpen(false); setDismissed(false); }}>
    <button type="button" aria-label={t("Информация: {label}", { label })} aria-describedby={id} aria-expanded={open} onFocus={() => setDismissed(false)} onClick={() => { setDismissed(false); setOpen(current => !current); }} onBlur={() => setOpen(false)} onKeyDown={event => { if (event.key === "Escape") { event.stopPropagation(); setOpen(false); setDismissed(true); event.currentTarget.blur(); } }}>ⓘ</button>
    <span id={id} role="tooltip">{t(tip)}</span>
  </span>;
}
