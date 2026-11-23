"use client";

import { useRef, useState, type FormEvent } from "react";
import { BrowserApiError, changeAccountPassword } from "@/lib/browser-api";
import { sessionChangedEvent } from "@/lib/brand";
import { useI18n } from "./i18n-provider";

export function PasswordChange({ liveMode }: { liveMode: boolean }) {
  const { t } = useI18n();
  const busy = useRef(false);
  const [pending, setPending] = useState(false);
  const [message, setMessage] = useState("");
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy.current) return;
    const form = event.currentTarget;
    const data = new FormData(form);
    busy.current = true; setPending(true); setMessage("");
    try {
      if (liveMode) {
        await changeAccountPassword(String(data.get("current")), String(data.get("new")));
        window.dispatchEvent(new Event(sessionChangedEvent));
        setMessage(t("Пароль изменён.", "Your password has been changed."));
      } else setMessage(t("В деморежиме пароль не сохраняется.", "Demo mode does not save passwords."));
      form.reset();
    } catch (error) {
      setMessage(error instanceof BrowserApiError && error.status === 401 ? t("Проверьте текущий пароль и сессию.", "Check your current password and session.") :
        error instanceof Error ? error.message : t("Не удалось изменить пароль.", "Could not change the password."));
    } finally { busy.current = false; setPending(false); }
  }
  return <details><summary>{t("Изменить пароль", "Change password")}</summary>
    <form className="account-profile-form" onSubmit={submit}>
      <label><span>{t("Текущий пароль", "Current password")}</span><input name="current" type="password" autoComplete="current-password" maxLength={256} required /></label>
      <label><span>{t("Новый пароль", "New password")}</span><input name="new" type="password" autoComplete="new-password" minLength={10} maxLength={256} required /></label>
      <p>{t("От 10 до 256 символов. Используйте заглавную и строчную буквы, цифру и специальный знак.", "Use 10 to 256 characters, including uppercase and lowercase letters, a number and a symbol.")}</p>
      <div className="profile-form-footer"><span role="status">{message}</span><button type="submit" className="button button-primary" disabled={pending}>{t("Изменить пароль", "Change password")}</button></div>
    </form>
  </details>;
}
