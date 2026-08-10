export interface AdminSession {
  id: string;
  email: string;
  displayName: string;
  role: string | number;
  walletId: string;
  availableAtoms: number;
  reservedAtoms: number;
}

interface CsrfResponse {
  token: string;
  header: string;
}

export class AuthRequestError extends Error {
  constructor(
    public readonly status: number,
    message: string,
  ) {
    super(message);
    this.name = "AuthRequestError";
  }
}

const readError = async (response: Response, fallback: string) => {
  try {
    const body = (await response.json()) as { title?: string; detail?: string; error?: string };
    return body.detail ?? body.title ?? body.error ?? fallback;
  } catch {
    return fallback;
  }
};

export const isAdminSession = (session: AdminSession) =>
  session.role === "Admin" || session.role === "ADMIN" || session.role === 1;

export async function getCurrentAdmin(): Promise<AdminSession> {
  const response = await fetch("/api/auth/me", {
    credentials: "include",
    headers: { Accept: "application/json" },
    cache: "no-store",
  });

  if (!response.ok) {
    throw new AuthRequestError(response.status, await readError(response, "Не удалось проверить сессию"));
  }

  const session = (await response.json()) as AdminSession;
  if (!isAdminSession(session)) {
    throw new AuthRequestError(403, "Для этой панели нужна роль администратора");
  }

  return session;
}

export async function loginAdmin(email: string, password: string): Promise<AdminSession> {
  const csrfResponse = await fetch("/api/auth/csrf", {
    credentials: "include",
    headers: { Accept: "application/json" },
    cache: "no-store",
  });

  if (!csrfResponse.ok) {
    throw new AuthRequestError(csrfResponse.status, await readError(csrfResponse, "Не удалось получить CSRF-токен"));
  }

  const csrf = (await csrfResponse.json()) as CsrfResponse;
  const response = await fetch("/api/auth/login", {
    method: "POST",
    credentials: "include",
    headers: {
      Accept: "application/json",
      "Content-Type": "application/json",
      [csrf.header || "X-CSRF-TOKEN"]: csrf.token,
    },
    body: JSON.stringify({ email: email.trim(), password }),
  });

  if (!response.ok) {
    const message = response.status === 401
      ? "Неверный email или пароль"
      : await readError(response, "Не удалось войти в панель");
    throw new AuthRequestError(response.status, message);
  }

  const session = (await response.json()) as AdminSession;
  if (!isAdminSession(session)) {
    throw new AuthRequestError(403, "Аккаунт не имеет роли администратора");
  }

  return session;
}
