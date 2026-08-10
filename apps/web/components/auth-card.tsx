"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { ArrowRight, Check, Eye, EyeOff, LockKeyhole, Mail, UserRound } from "lucide-react";
import { FormEvent, useState } from "react";
import { BrowserApiError, login, register as registerUser } from "@/lib/browser-api";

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

export function AuthCard({ mode }: { mode: "login" | "register" }) {
  const isRegister = mode === "register";
  const router = useRouter();
  const [passwordVisible, setPasswordVisible] = useState(false);
  const [message, setMessage] = useState("");
  const [pending, setPending] = useState(false);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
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
      window.dispatchEvent(new Event("puls:session-changed"));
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
        <h1>{isRegister ? "Начните с 100 000 демо-очков" : "Войдите в Пульс"}</h1>
        <p>{isRegister ? "Проверьте идеи на открытом рынке — с безопасными демо-кредитами." : "Ваши позиции, заявки и место в сезоне уже ждут."}</p>
      </div>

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

        {isRegister ? (
          <label className="checkbox-label"><input type="checkbox" required /><span><Check size={13} /></span><p>Я понимаю, что демо-кредиты не имеют денежной ценности, и принимаю <button type="button">правила демо-платформы</button>.</p></label>
        ) : (
          <div className="login-extras"><label className="checkbox-label compact"><input type="checkbox" /><span><Check size={13} /></span><p>Запомнить меня</p></label><button type="button">Забыли пароль?</button></div>
        )}

        <button className="button button-primary auth-submit" type="submit" disabled={pending}>{pending ? "Подключаем…" : isRegister ? "Создать аккаунт" : "Войти"}<ArrowRight size={18} /></button>
        <div role="alert" aria-live="polite" className={message ? "auth-message visible error" : "auth-message"}>{message}</div>
      </form>

      <p className="auth-switch">
        {isRegister ? "Уже есть аккаунт?" : "Впервые на Пульсе?"}
        <Link href={isRegister ? "/login" : "/register"}>{isRegister ? "Войти" : "Создать аккаунт"}</Link>
      </p>
    </div>
  );
}
