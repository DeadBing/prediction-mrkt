"use client";

import { useRouter } from "next/navigation";
import { FormEvent, useState } from "react";
import { AuthRequestError, loginAdmin } from "@/lib/auth-api";
import { Icon } from "./icon";

const demoCredentials = {
  email: "admin@forecast.local",
  password: "ChangeMe123!",
};

export function AdminLogin() {
  const router = useRouter();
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
      setError(requestError instanceof AuthRequestError ? requestError.message : "API недоступен. Проверьте, запущен ли backend.");
      setSubmitting(false);
    }
  };

  const useDemo = () => {
    setEmail(demoCredentials.email);
    setPassword(demoCredentials.password);
    setError(null);
  };

  return (
    <main className="login-page">
      <div className="login-visual" aria-hidden="true">
        <div className="login-visual__brand">
          <span className="brand__mark"><i /><i /><i /></span>
          <span><strong>ПУЛЬС</strong><small>market operations</small></span>
        </div>
        <div className="login-orbit login-orbit--outer"><i /><i /><i /></div>
        <div className="login-orbit login-orbit--inner"><i /><i /></div>
        <div className="login-visual__copy">
          <span><Icon name="shield" width={16} height={16} /> Защищённый контур</span>
          <h1>Рынок под контролем,<br />решения — с evidence.</h1>
          <p>Операционная панель для demo prediction market.</p>
        </div>
        <div className="login-health">
          <span className="environment-chip__pulse" />
          <div><strong>Система доступна</strong><small>Cookie-сессия · CSRF-защита · системный журнал</small></div>
        </div>
      </div>

      <section className="login-panel">
        <div className="login-card">
          <div className="login-card__mobile-brand">
            <span className="brand__mark"><i /><i /><i /></span><strong>ПУЛЬС</strong>
          </div>
          <div className="login-card__heading">
            <span className="eyebrow">Операционная панель</span>
            <h2>Войти как администратор</h2>
            <p>Сессия хранится в защищённой HttpOnly cookie.</p>
          </div>

          <form className="login-form" onSubmit={submit}>
            <label>
              <span>Email</span>
              <div className="login-input"><Icon name="users" width={17} height={17} /><input type="email" value={email} onChange={(event) => setEmail(event.target.value)} autoComplete="username" placeholder="admin@example.com" required autoFocus /></div>
            </label>
            <label>
              <span>Пароль</span>
              <div className="login-input"><Icon name="lock" width={17} height={17} /><input type={showPassword ? "text" : "password"} value={password} onChange={(event) => setPassword(event.target.value)} autoComplete="current-password" placeholder="Введите пароль" required /><button type="button" onClick={() => setShowPassword((current) => !current)} aria-label={showPassword ? "Скрыть пароль" : "Показать пароль"}><Icon name="eye" width={17} height={17} /></button></div>
            </label>

            {error ? <div className="login-error" role="alert"><Icon name="flag" width={16} height={16} /><span>{error}</span></div> : null}

            <button className="button button--primary login-submit" type="submit" disabled={submitting}>
              {submitting ? <span className="button-spinner" /> : <Icon name="arrow-right" width={17} height={17} />}
              {submitting ? "Проверяем сессию…" : "Войти в панель"}
            </button>
          </form>

          <div className="demo-credentials">
            <div><span className="section-icon"><Icon name="sparkles" width={17} height={17} /></span><div><strong>Demo-доступ</strong><small>Только для локального MVP</small></div><button type="button" onClick={useDemo}>Подставить</button></div>
            <dl><div><dt>Email</dt><dd>{demoCredentials.email}</dd></div><div><dt>Пароль</dt><dd>{demoCredentials.password}</dd></div></dl>
          </div>

          <p className="login-footnote"><Icon name="lock" width={13} height={13} /> Данные отправляются напрямую в same-origin `/api/auth`.</p>
        </div>
      </section>
    </main>
  );
}
