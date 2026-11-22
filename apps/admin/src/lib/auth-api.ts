/**
 * Administrator session (ADR 0004). Administrators are separate accounts that sign in through `/api/admin/auth`
 * into their own cookie; a client session of the public site never opens this panel. The session carries the
 * administrator's white label, role and effective permissions, which the shell uses to show only permitted sections.
 */
export interface AdminSession {
  id: string;
  email: string;
  displayName: string;
  role: string | number;
  isSuperAdmin?: boolean;
  whiteLabelId?: string;
  whiteLabelName?: string;
  isPlatform?: boolean;
  adminRoleId?: string;
  adminRoleKey?: string | null;
  adminRoleName?: string;
  permissions?: string[];
}

interface CsrfResponse {
  token: string;
  header: string;
}

export const adminAuthBase = "/api/admin/auth";

export async function getAdminCsrf(): Promise<CsrfResponse> {
  const response = await fetch(`${adminAuthBase}/csrf`, {
    credentials: "include",
    headers: { Accept: "application/json" },
    cache: "no-store",
  });
  if (!response.ok) {
    throw new AuthRequestError(response.status, await readError(response, "Не удалось получить CSRF-токен"));
  }
  return response.json() as Promise<CsrfResponse>;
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

const authErrorMessages: Record<string, string> = {
  csrf_validation_failed: "Сессия формы устарела. Обновите страницу и повторите действие.",
};

const readError = async (response: Response, fallback: string) => {
  try {
    const body = (await response.json()) as { title?: string; detail?: string; error?: string };
    if (body.error && authErrorMessages[body.error]) return authErrorMessages[body.error];
    return fallback;
  } catch {
    return fallback;
  }
};

export const isAdminSession = (session: AdminSession) =>
  session.role === "Admin" || session.role === "ADMIN" || session.role === 1;

/** Whether the session holds a permission. A super admin holds every permission. */
export const hasPermission = (session: AdminSession | null | undefined, permission: string) =>
  !!session && (session.isSuperAdmin === true || (session.permissions ?? []).includes(permission));

export const canReadBrands = (session: AdminSession | null | undefined) =>
  ["platform.white-labels", "wl-settings.manage", "market-visibility.manage"].some(permission => hasPermission(session, permission));

export async function getCurrentAdmin(): Promise<AdminSession> {
  const response = await fetch(`${adminAuthBase}/me`, {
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
  const csrf = await getAdminCsrf();
  const response = await fetch(`${adminAuthBase}/login`, {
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

export async function logoutAdmin(): Promise<void> {
  const csrf = await getAdminCsrf();
  const response = await fetch(`${adminAuthBase}/logout`, {
    method: "POST",
    credentials: "include",
    headers: { Accept: "application/json", [csrf.header || "X-CSRF-TOKEN"]: csrf.token },
  });
  if (!response.ok) {
    throw new AuthRequestError(response.status, await readError(response, "Не удалось выйти из панели"));
  }
}
