// The auth forms set noValidate so that every message is bilingual. Browser-native validation
// bubbles follow the browser UI language, not the page locale, so they cannot be used here.
export type AuthValidationCode =
  | "email_required"
  | "email_invalid"
  | "password_required"
  | "password_weak"
  | "display_name_length"
  | "handle_invalid";

export interface AuthFormValues {
  email: string;
  password: string;
  displayName: string;
  handle: string;
}

const emailPattern = /^[^\s@]+@[^\s@]+\.[^\s@]{2,}$/;
const handlePattern = /^[a-z0-9][a-z0-9_]{2,23}$/;

export function normalizeHandle(handle: string): string {
  return handle.trim().toLocaleLowerCase("en");
}

export function isStrongPassword(password: string): boolean {
  const characters = Array.from(password);
  const hasUpper = characters.some((character) => character.toUpperCase() === character && character.toLowerCase() !== character);
  const hasLower = characters.some((character) => character.toLowerCase() === character && character.toUpperCase() !== character);
  const hasDigit = characters.some((character) => /\p{N}/u.test(character));
  const hasSymbol = characters.some((character) => !/[\p{L}\p{N}]/u.test(character));
  return password.length >= 10 && hasUpper && hasLower && hasDigit && hasSymbol;
}

export function validateAuthForm(mode: "login" | "register", values: AuthFormValues): AuthValidationCode | null {
  const email = values.email.trim();
  if (!email) return "email_required";
  if (!emailPattern.test(email)) return "email_invalid";

  if (mode === "register") {
    const displayName = values.displayName.trim();
    if (displayName.length < 2 || displayName.length > 40) return "display_name_length";
    if (!handlePattern.test(normalizeHandle(values.handle))) return "handle_invalid";
  }

  if (!values.password) return "password_required";
  if (mode === "register" && !isStrongPassword(values.password)) return "password_weak";

  return null;
}
