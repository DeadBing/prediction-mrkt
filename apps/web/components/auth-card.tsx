"use client";

import { SiteLink as Link, useBrandBasePath } from "@/components/site-link";
import { authReturnPath } from "@/lib/white-label-path";
import { useRouter } from "next/navigation";
import { ArrowRight, Check, Eye, EyeOff, LockKeyhole, Mail, UserRound } from "lucide-react";
import { FormEvent, useRef, useState } from "react";
import { BrowserApiError, googleOAuthStartPath, joinWhiteLabel, login, register as registerUser } from "@/lib/browser-api";
import { brandName, notifyCredentialsChanged } from "@/lib/brand";
import { useI18n } from "./i18n-provider";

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

function validateRegistrationPassword(password: string, message: string): string | null {
  const characters = Array.from(password);
  const hasUpper = characters.some((character) => character.toUpperCase() === character && character.toLowerCase() !== character);
  const hasLower = characters.some((character) => character.toLowerCase() === character && character.toUpperCase() !== character);
  const hasDigit = characters.some((character) => /\p{N}/u.test(character));
  const hasSymbol = characters.some((character) => !/[\p{L}\p{N}]/u.test(character));
  return password.length >= 10 && hasUpper && hasLower && hasDigit && hasSymbol
    ? null
    : message;
}

export function AuthCard({ mode, oauthError, returnUrl }: { mode: "login" | "register"; oauthError?: string; returnUrl?: string }) {
  const { t } = useI18n();
  const isRegister = mode === "register";
  const router = useRouter();
  const destination = authReturnPath(returnUrl, useBrandBasePath());
  const consentRef = useRef<HTMLInputElement>(null);
  const [passwordVisible, setPasswordVisible] = useState(false);
  const [vusdAcknowledged, setVusdAcknowledged] = useState(false);
  const [consentError, setConsentError] = useState(false);
  const [message, setMessage] = useState("");
  const [pending, setPending] = useState(false);
  // An existing account without a client on this white label may join it by confirming its password (ADR 0004).
  const [joinOffer, setJoinOffer] = useState<{ email: string; password: string; handle?: string; displayName?: string } | null>(null);
  const oauthErrorMessages: Record<string, string> = {
    google_not_configured: t("Вход через Google пока не настроен. Войдите по электронной почте.", "Google sign-in is not configured yet. Sign in with email."),
    oauth_failed: t("Google не завершил вход. Попробуйте ещё раз или войдите по электронной почте.", "Google did not complete sign-in. Try again or sign in with email."),
    google_account_not_found: t("Эта вкладка использует прежний сценарий входа. Обновите страницу и повторите вход через Google.", "This tab is using an outdated sign-in flow. Refresh the page and try Google again."),
    email_not_verified: t("Google не подтвердил электронную почту этого аккаунта.", "Google has not verified this account’s email address."),
    account_blocked: t("Этот аккаунт заблокирован.", "This account is blocked."),
    admin_link_forbidden: t("Для аккаунта администратора публичный вход через Google отключён.", "Public Google sign-in is disabled for administrator accounts."),
    white_label_unavailable: t("Этот сайт сейчас недоступен.", "This site is currently unavailable."),
    registration_unavailable: t("Регистрация временно недоступна. Попробуйте ещё раз позже.", "Registration is temporarily unavailable. Try again later."),
  };
  const oauthErrorMessage = oauthError
    ? (Object.hasOwn(oauthErrorMessages, oauthError)
      ? oauthErrorMessages[oauthError]
      : t("Не удалось завершить вход через Google. Попробуйте ещё раз или войдите по электронной почте.", "Could not complete Google sign-in. Try again or sign in with email."))
    : undefined;

  function requireVusdAcknowledgement(): boolean {
    if (vusdAcknowledged) return true;
    setConsentError(true);
    consentRef.current?.focus();
    return false;
  }

  function startGoogleAuthentication() {
    if (!requireVusdAcknowledgement()) return;
    window.location.assign(googleOAuthStartPath(mode, destination));
  }

  async function completeSignIn() {
    notifyCredentialsChanged();
    router.replace(destination);
    router.refresh();
  }

  async function join() {
    if (!joinOffer || pending) return;
    setPending(true);
    setMessage("");
    try {
      await joinWhiteLabel(joinOffer);
      setJoinOffer(null);
      await completeSignIn();
    } catch (error) {
      setMessage(error instanceof BrowserApiError
        ? (error.status === 401 ? t("Неверная электронная почта или пароль.", "Incorrect email or password.") : error.message)
        : t("Не удалось связаться с сервером. Попробуйте ещё раз.", "Could not reach the server. Try again."));
    } finally {
      setPending(false);
    }
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (isRegister && !requireVusdAcknowledgement()) return;
    const form = new FormData(event.currentTarget);
    const email = String(form.get("email") ?? "").trim();
    const password = String(form.get("password") ?? "");
    const displayName = String(form.get("displayName") ?? "").trim();
    const handle = String(form.get("handle") ?? "").trim().toLocaleLowerCase("en");
    if (isRegister) {
      if (displayName.length < 2 || displayName.length > 40) {
        setMessage(t("Публичное имя должно содержать от 2 до 40 символов.", "Public name must contain 2 to 40 characters."));
        return;
      }
      if (!/^[a-z0-9][a-z0-9_]{2,23}$/.test(handle)) {
        setMessage(t("Никнейм: 3–24 символа, латинские буквы, цифры или _. Первый символ — буква или цифра.", "Handle: 3–24 characters using Latin letters, numbers, or _. Start with a letter or number."));
        return;
      }
      const passwordError = validateRegistrationPassword(password, t(
        "Пароль должен содержать минимум 10 символов, заглавную и строчную буквы, цифру и специальный знак.",
        "Password must contain at least 10 characters, uppercase and lowercase letters, a number, and a symbol.",
      ));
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
      await completeSignIn();
    } catch (error) {
      if (error instanceof BrowserApiError && (error.code === "account_exists_join_required" || error.code === "white_label_join_required")) {
        setJoinOffer({ email, password, ...(isRegister ? { handle, displayName } : {}) });
        setMessage(error.message);
      } else if (error instanceof BrowserApiError && error.code === "email_already_registered") {
        setMessage(t("Аккаунт с такой электронной почтой уже существует.", "An account with this email already exists."));
      } else if (error instanceof BrowserApiError && error.code === "handle_already_registered") {
        setMessage(t("Этот никнейм уже занят. Попробуйте другой.", "This handle is already taken. Try another one."));
      } else if (error instanceof BrowserApiError) {
        setMessage(error.status === 401 ? t("Неверная электронная почта или пароль.", "Incorrect email or password.") : error.message);
      } else {
        setMessage(t("Не удалось связаться с сервером. Попробуйте ещё раз.", "Could not reach the server. Try again."));
      }
    } finally {
      setPending(false);
    }
  }

  return (
    <div className="auth-card">
      <div className="auth-card-heading">
        <h1>{isRegister ? t("Начните с 10 000 VUSD", "Start with 10,000 VUSD") : t(`Войдите в ${brandName}`, `Sign in to ${brandName}`)}</h1>
        <p>{isRegister ? t("Один стартовый виртуальный грант. VUSD не имеет денежной стоимости.", "One starting virtual grant. VUSD has no cash value.") : t("Ваши позиции, заявки, сделки и история баланса уже ждут.", "Your positions, orders, trades, and balance history are waiting.")}</p>
      </div>

      {oauthErrorMessage ? <div role="alert" className="auth-message auth-oauth-message visible error">{oauthErrorMessage}</div> : null}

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
        <p>{isRegister
          ? t("Я понимаю: VUSD — виртуальный баланс без денежной стоимости; его нельзя купить, вывести, обменять или конвертировать.", "I understand that VUSD is a virtual balance with no cash value; it cannot be bought, withdrawn, exchanged, or converted.")
          : t("Если Google-аккаунт используется впервые, будет создан профиль с VUSD. Я понимаю: это виртуальный баланс без денежной стоимости; его нельзя купить, вывести, обменять или конвертировать.", "If this Google account is new, a profile with VUSD will be created. I understand this is a virtual balance with no cash value and cannot be bought, withdrawn, exchanged, or converted.")}</p>
      </label>
      {consentError ? <div id="vusd-consent-error" role="alert" className="auth-message auth-consent-message visible error">{isRegister
        ? t("Подтвердите условия виртуального баланса, чтобы продолжить регистрацию.", "Accept the virtual balance terms to continue registration.")
        : t("Подтвердите условия виртуального баланса, чтобы продолжить с Google.", "Accept the virtual balance terms to continue with Google.")}</div> : null}
      <button className="auth-google-button" type="button" onClick={startGoogleAuthentication} aria-describedby="google-auth-disclosure">
        <GoogleMark />
        <span>{t("Продолжить с Google", "Continue with Google")}</span>
      </button>
      <p id="google-auth-disclosure" className="auth-google-disclosure">
        {t(`Продолжая с Google, вы подтверждаете: связанный аккаунт ${brandName} будет открыт, а если его ещё нет — создан новый. VUSD — виртуальный баланс, который нельзя купить, вывести, обменять или конвертировать.`, `By continuing with Google, you confirm that the linked ${brandName} account will be opened or a new one will be created. VUSD is a virtual balance that cannot be bought, withdrawn, exchanged, or converted.`)}
      </p>

      <div className="auth-divider" aria-hidden="true"><span>{t("или по электронной почте", "or use email")}</span></div>

      <form className="auth-form" onSubmit={submit}>
        {isRegister && (
          <label>
            <span>{t("Публичное имя", "Public name")}</span>
            <div className="auth-input"><UserRound size={18} aria-hidden="true" /><input name="displayName" autoComplete="name" minLength={2} maxLength={40} placeholder={t("Как вас называть", "How should we call you?")} required /></div>
          </label>
        )}
        {isRegister && (
          <label>
            <span>{t("Никнейм", "Handle")}</span>
            <div className="auth-input"><span className="at-symbol">@</span><input name="handle" autoComplete="username" pattern="[A-Za-z0-9][A-Za-z0-9_]{2,23}" minLength={3} maxLength={24} placeholder="your_handle" aria-describedby="handle-hint" required /></div>
            <small id="handle-hint">{t("3–24 символа: латиница, цифры и _. Начните с буквы или цифры.", "3–24 characters: Latin letters, numbers, and _. Start with a letter or number.")}</small>
          </label>
        )}
        <label>
          <span>{t("Электронная почта", "Email")}</span>
          <div className="auth-input"><Mail size={18} aria-hidden="true" /><input type="email" name="email" autoComplete="email" placeholder={t("name@example.ru", "name@example.com")} required /></div>
        </label>
        <label>
          <span>{t("Пароль", "Password")}</span>
          <div className="auth-input"><LockKeyhole size={18} aria-hidden="true" /><input type={passwordVisible ? "text" : "password"} name="password" autoComplete={isRegister ? "new-password" : "current-password"} minLength={isRegister ? 10 : 1} placeholder={isRegister ? t("10+ символов, Aa, 1, !", "10+ characters, Aa, 1, !") : t("Ваш пароль", "Your password")} aria-describedby={isRegister ? "password-hint" : undefined} required /><button type="button" aria-label={passwordVisible ? t("Скрыть пароль", "Hide password") : t("Показать пароль", "Show password")} onClick={() => setPasswordVisible((value) => !value)}>{passwordVisible ? <EyeOff size={18} /> : <Eye size={18} />}</button></div>
          {isRegister && <small id="password-hint">{t("Минимум 10 символов, верхний и нижний регистр, цифра и специальный знак.", "At least 10 characters with upper and lower case, a number, and a symbol.")}</small>}
        </label>

        {!isRegister ? (
          <div className="login-extras"><p>{t("Сессия хранится в защищённой cookie этого устройства.", "Your session is stored in a secure cookie on this device.")}</p></div>
        ) : null}

        <button className="button button-primary auth-submit" type="submit" disabled={pending}>{pending ? t("Подключаем…", "Connecting…") : isRegister ? t("Создать аккаунт", "Create account") : t("Войти", "Sign in")}<ArrowRight size={18} /></button>
        <div role="alert" aria-live="polite" className={message ? "auth-message visible error" : "auth-message"}>{message}</div>
        {joinOffer ? (
          <button className="button button-secondary auth-submit" type="button" disabled={pending} onClick={() => void join()}>
            {t("Открыть счёт на этом сайте", "Open an account on this site")}<ArrowRight size={18} />
          </button>
        ) : null}
      </form>

      <p className="auth-switch">
        {isRegister ? t("Уже есть аккаунт?", "Already have an account?") : t(`Впервые в ${brandName}?`, `New to ${brandName}?`)}
        <Link href={`${isRegister ? "/login" : "/register"}${returnUrl ? `?returnUrl=${encodeURIComponent(destination)}` : ""}`}>{isRegister ? t("Войти", "Sign in") : t("Создать аккаунт", "Create account")}</Link>
      </p>
    </div>
  );
}
