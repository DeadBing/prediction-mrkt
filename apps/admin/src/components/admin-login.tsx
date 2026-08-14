"use client";

import { useRouter } from "next/navigation";
import { FormEvent, useState } from "react";
import { useAdminI18n } from "@/i18n/provider";
import { AuthRequestError, loginAdmin } from "@/lib/auth-api";
import { brandName } from "@/lib/brand";
import { BrandMark } from "./brand-mark";
import { Icon } from "./icon";
import { LocaleSwitch } from "./locale-switch";

export function AdminLogin() {
  const router = useRouter();
  const { t } = useAdminI18n();
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [showPassword, setShowPassword] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    setSubmitting(true);
    setError(null);

    try {
      await loginAdmin(email, password);
      router.replace("/");
      router.refresh();
    } catch (requestError) {
      setError(t(requestError instanceof AuthRequestError ? requestError.message : "API недоступен. Проверьте, запущен ли backend."));
      setSubmitting(false);
    }
  };

  return (
    <main className="login-page">
      <LocaleSwitch standalone />
      <div className="login-visual" aria-hidden="true">
        <div className="login-visual__brand">
          <span className="brand__mark"><BrandMark /></span>
          <span><strong>{brandName}</strong><small>{t("Рыночные операции")}</small></span>
        </div>
        <div className="login-orbit login-orbit--outer"><i /><i /><i /></div>
        <div className="login-orbit login-orbit--inner"><i /><i /></div>
        <div className="login-visual__copy">
          <span><Icon name="shield" width={16} height={16} /> {t("Защищённый контур")}</span>
          <h1>{t("Рынок под контролем,\nрешения — с evidence.").split("\n").map((line, index) => <span key={line}>{index ? <br /> : null}{line}</span>)}</h1>
          <p>{t("Операционная панель часовых рынков Premarex.")}</p>
        </div>
        <div className="login-health">
          <span className="environment-chip__pulse" />
          <div><strong>{t("Система доступна")}</strong><small>{t("Cookie-сессия · CSRF-защита · системный журнал")}</small></div>
        </div>
      </div>

      <section className="login-panel">
        <div className="login-card">
          <div className="login-card__mobile-brand">
            <span className="brand__mark"><BrandMark /></span><strong>{brandName}</strong>
          </div>
          <div className="login-card__heading">
            <span className="eyebrow">{t("Операционная панель")}</span>
            <h2>{t("Войти как администратор")}</h2>
            <p>{t("Сессия хранится в защищённой HttpOnly cookie.")}</p>
          </div>

          <form className="login-form" onSubmit={submit}>
            <label>
              <span>Email</span>
              <div className="login-input"><Icon name="users" width={17} height={17} /><input type="email" value={email} onChange={(event) => setEmail(event.target.value)} autoComplete="username" placeholder="admin@example.com" required autoFocus /></div>
            </label>
            <label>
              <span>{t("Пароль")}</span>
              <div className="login-input"><Icon name="lock" width={17} height={17} /><input type={showPassword ? "text" : "password"} value={password} onChange={(event) => setPassword(event.target.value)} autoComplete="current-password" placeholder={t("Введите пароль")} required /><button type="button" onClick={() => setShowPassword((current) => !current)} aria-label={t(showPassword ? "Скрыть пароль" : "Показать пароль")}><Icon name="eye" width={17} height={17} /></button></div>
            </label>

            {error ? <div className="login-error" role="alert"><Icon name="flag" width={16} height={16} /><span>{error}</span></div> : null}

            <button className="button button--primary login-submit" type="submit" disabled={submitting}>
              {submitting ? <span className="button-spinner" /> : <Icon name="arrow-right" width={17} height={17} />}
              {t(submitting ? "Проверяем сессию…" : "Войти в панель")}
            </button>
          </form>

          <p className="login-footnote"><Icon name="lock" width={13} height={13} /> {t("Данные отправляются напрямую в same-origin `/api/auth`.")}</p>
        </div>
      </section>
    </main>
  );
}
