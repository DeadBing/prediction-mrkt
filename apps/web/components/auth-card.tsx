"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { ArrowRight, Check, Eye, EyeOff, LockKeyhole, Mail, UserRound } from "lucide-react";
import { FormEvent, useRef, useState } from "react";
import { BrowserApiError, googleOAuthStartPath, login, register as registerUser } from "@/lib/browser-api";

const oauthErrorMessages: Record<string, string> = {
  google_not_configured: "Вход через Google пока не настроен. Войдите по электронной почте.",
  oauth_failed: "Google не завершил вход. Попробуйте ещё раз или войдите по электронной почте.",
  google_account_not_found: "Аккаунт с этим Google-входом ещё не создан. Перейдите к регистрации.",
  email_not_verified: "Google не подтвердил электронную почту этого аккаунта.",
  account_blocked: "Этот аккаунт заблокирован.",
  admin_link_forbidden: "Для аккаунта администратора публичный вход через Google отключён.",
  registration_unavailable: "Регистрация временно недоступна. Попробуйте ещё раз позже.",
};

function GoogleMark() {
  return (
    <svg viewBox="0 0 18 18" width="18" height="18" aria-hidden="true">
      <path fill="#4285f4" d="M17.64 9.205c0-.638-.057-1.252-.164-1.841H9v3.482h4.844a4.14 4.14 0 0 1-1.797 2.716v2.258h2.909c1.702-1.567 2.684-3.874 2.684-6.615Z" />
      <path fill="#34a853" d="M9 18c2.43 0 4.467-.806 5.956-2.18l-2.909-2.257c-.806.54-1.837.859-3.047.859-2.344 0-4.329-1.585-5.037-3.711H.956v2.333A9 9 0 0 0 9 18Z" />
      <path fill="#fbbc05" d="M3.963 10.711A5.41 5.41 0 0 1 3.682 9c0-.594.102-1.172.281-1.711V4.956H.956A9 9 0 0 0 0 9c0 1.452.347 2.827.956 4.044l3.007-2.333Z" />
      <path fill="#ea4335" d="M9 3.578c1.322 0 2.508.454 3.441 1.346l2.582-2.582C13.463.892 11.426 0 9 0A9 9 0 0 0 .956 4.956l3.007 2.333C4.671 5.163 6.656 3.578 9 3.578Z" />
    </svg>
  );
}

function validateRegistrationPassword(password: string): string | null {
  const characters = Array.from(password);
  const hasUpper = characters.some((character) => character.toUpperCase() === character && character.toLowerCase() !== character);
  const hasLower = characters.some((character) => character.toLowerCase() === character && character.toUpperCase() !== character);
  const hasDigit = characters.some((character) => /\p{N}/u.test(character));
  const hasSymbol = characters.some((character) => !/[\p{L}\p{N}]/u.test(character));
  return password.length >= 10 && hasUpper && hasLower && hasDigit && hasSymbol
    ? null
    : "Пароль должен содержать минимум 10 символов, заглавную и строчную буквы, цифру и специальный знак.";
}

export function AuthCard({ mode, oauthError }: { mode: "login" | "register"; oauthError?: string }) {
  const isRegister = mode === "register";
  const router = useRouter();
  const consentRef = useRef<HTMLInputElement>(null);
  const [passwordVisible, setPasswordVisible] = useState(false);
  const [vusdAcknowledged, setVusdAcknowledged] = useState(false);
  const [consentError, setConsentError] = useState(false);
  const [message, setMessage] = useState("");
  const [pending, setPending] = useState(false);
  const oauthErrorMessage = oauthError && Object.hasOwn(oauthErrorMessages, oauthError)
    ? oauthErrorMessages[oauthError]
    : undefined;

  function requireVusdAcknowledgement(): boolean {
    if (!isRegister || vusdAcknowledged) return true;
    setConsentError(true);
    consentRef.current?.focus();
    return false;
  }

  function startGoogleAuthentication() {
    if (!requireVusdAcknowledgement()) return;
    window.location.assign(googleOAuthStartPath("register"));
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!requireVusdAcknowledgement()) return;
    const form = new FormData(event.currentTarget);
    const email = String(form.get("email") ?? "").trim();
    const password = String(form.get("password") ?? "");
    const displayName = String(form.get("displayName") ?? "").trim();
    const handle = String(form.get("handle") ?? "").trim().toLocaleLowerCase("en");
    if (isRegister) {
      if (displayName.length < 2 || displayName.length > 40) {
        setMessage("Публичное имя должно содержать от 2 до 40 символов.");
        return;
      }
      if (!/^[a-z0-9][a-z0-9_]{2,23}$/.test(handle)) {
        setMessage("Никнейм: 3–24 символа, латинские буквы, цифры или _. Первый символ — буква или цифра.");
        return;
      }
      const passwordError = validateRegistrationPassword(password);
      if (passwordError) {
        setMessage(passwordError);
        return;
      }
    }

    setPending(true);
    setMessage("");
    try {
      if (isRegister) await registerUser({ email, handle, displayName, password });
      else await login({ email, password });
      window.dispatchEvent(new Event("qanta:session-changed"));
      router.replace("/portfolio");
      router.refresh();
    } catch (error) {
      if (error instanceof BrowserApiError && error.code === "email_already_registered") {
        setMessage("Аккаунт с такой электронной почтой уже существует.");
      } else if (error instanceof BrowserApiError && error.code === "handle_already_registered") {
        setMessage("Этот никнейм уже занят. Попробуйте другой.");
      } else if (error instanceof BrowserApiError) {
        setMessage(error.status === 401 ? "Неверная электронная почта или пароль." : error.message);
      } else {
        setMessage("Не удалось связаться с сервером. Попробуйте ещё раз.");
      }
    } finally {
      setPending(false);
    }
  }

  return (
    <div className="auth-card">
      <div className="auth-card-heading">
        <span className="section-kicker">{isRegister ? "Новый участник" : "С возвращением"}</span>
        <h1>{isRegister ? "Начните с 10 000 VUSD" : "Войдите в Qanta"}</h1>
        <p>{isRegister ? "Один стартовый виртуальный грант. VUSD не имеет денежной стоимости." : "Ваши позиции, заявки, сделки и история баланса уже ждут."}</p>
      </div>

      {oauthErrorMessage ? <div role="alert" className="auth-message auth-oauth-message visible error">{oauthErrorMessage}</div> : null}

      {isRegister ? (
        <>
          <label className="checkbox-label auth-vusd-consent">
            <input
              ref={consentRef}
              type="checkbox"
              checked={vusdAcknowledged}
              aria-invalid={consentError || undefined}
              aria-describedby={consentError ? "vusd-consent-error" : undefined}
              onChange={(event) => {
                setVusdAcknowledged(event.currentTarget.checked);
                if (event.currentTarget.checked) setConsentError(false);
              }}
            />
            <span><Check size={13} /></span>
            <p>Я понимаю: VUSD — virtual balance без денежной стоимости; его нельзя купить, вывести, обменять или конвертировать.</p>
          </label>
          {consentError ? <div id="vusd-consent-error" role="alert" className="auth-message auth-consent-message visible error">Подтвердите условия виртуального баланса, чтобы продолжить регистрацию.</div> : null}
          <button className="auth-google-button" type="button" onClick={startGoogleAuthentication} aria-describedby="google-auth-disclosure">
            <GoogleMark />
            <span>Продолжить с Google</span>
          </button>
        </>
      ) : (
        <a className="auth-google-button" href={googleOAuthStartPath("login")} aria-describedby="google-auth-disclosure">
          <GoogleMark />
          <span>Продолжить с Google</span>
        </a>
      )}
      <p id="google-auth-disclosure" className="auth-google-disclosure">
        {isRegister
          ? "Продолжая через Google, вы создаёте аккаунт Qanta. VUSD — виртуальный баланс: его нельзя вывести или обменять."
          : "Продолжая через Google, вы входите в существующий аккаунт Qanta."}
      </p>

      <div className="auth-divider" aria-hidden="true"><span>или по электронной почте</span></div>

      <form className="auth-form" onSubmit={submit}>
        {isRegister && (
          <label>
            <span>Публичное имя</span>
            <div className="auth-input"><UserRound size={18} aria-hidden="true" /><input name="displayName" autoComplete="name" minLength={2} maxLength={40} placeholder="Как вас называть" required /></div>
          </label>
        )}
        {isRegister && (
          <label>
            <span>Никнейм</span>
            <div className="auth-input"><span className="at-symbol">@</span><input name="handle" autoComplete="username" pattern="[A-Za-z0-9][A-Za-z0-9_]{2,23}" minLength={3} maxLength={24} placeholder="your_handle" aria-describedby="handle-hint" required /></div>
            <small id="handle-hint">3–24 символа: латиница, цифры и _. Начните с буквы или цифры.</small>
          </label>
        )}
        <label>
          <span>Электронная почта</span>
          <div className="auth-input"><Mail size={18} aria-hidden="true" /><input type="email" name="email" autoComplete="email" placeholder="name@example.ru" required /></div>
        </label>
        <label>
          <span>Пароль</span>
          <div className="auth-input"><LockKeyhole size={18} aria-hidden="true" /><input type={passwordVisible ? "text" : "password"} name="password" autoComplete={isRegister ? "new-password" : "current-password"} minLength={isRegister ? 10 : 1} placeholder={isRegister ? "10+ символов, Aa, 1, !" : "Ваш пароль"} aria-describedby={isRegister ? "password-hint" : undefined} required /><button type="button" aria-label={passwordVisible ? "Скрыть пароль" : "Показать пароль"} onClick={() => setPasswordVisible((value) => !value)}>{passwordVisible ? <EyeOff size={18} /> : <Eye size={18} />}</button></div>
          {isRegister && <small id="password-hint">Минимум 10 символов, верхний и нижний регистр, цифра и специальный знак.</small>}
        </label>

        {!isRegister ? (
          <div className="login-extras"><p>Сессия хранится в защищённой cookie этого устройства.</p></div>
        ) : null}

        <button className="button button-primary auth-submit" type="submit" disabled={pending}>{pending ? "Подключаем…" : isRegister ? "Создать аккаунт" : "Войти"}<ArrowRight size={18} /></button>
        <div role="alert" aria-live="polite" className={message ? "auth-message visible error" : "auth-message"}>{message}</div>
      </form>

      <p className="auth-switch">
        {isRegister ? "Уже есть аккаунт?" : "Впервые в Qanta?"}
        <Link href={isRegister ? "/login" : "/register"}>{isRegister ? "Войти" : "Создать аккаунт"}</Link>
      </p>
    </div>
  );
}
