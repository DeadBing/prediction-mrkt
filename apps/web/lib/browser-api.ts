import type { OrderSide, OrderTimeInForce } from "./types";

const browserApiBaseUrl = (process.env.NEXT_PUBLIC_API_BASE_URL?.trim() || "/api").replace(/\/+$/, "");

interface CsrfResponse {
  token: string;
  header: string;
}

interface ErrorPayload {
  title?: string;
  detail?: string;
  error?: string;
}

export interface AuthenticatedUser {
  id: string;
  email: string;
  handle: string;
  displayName: string;
  avatarUrl?: string | null;
  bio?: string | null;
  isPublic?: boolean;
  role: "User" | "Admin";
  walletId: string;
  availableAtoms: number;
  reservedAtoms: number;
}

export interface PlaceOrderInput {
  marketId: string;
  outcomeId: string;
  side: OrderSide;
  timeInForce: OrderTimeInForce;
  priceVusd: number;
  quantity: number;
  clientOrderId?: string;
}

export interface PlaceOrderResponse {
  orderId: string;
  status: string;
  filledQuantity: number;
  remainingQuantity: number;
  selfTradePrevented: boolean;
  fills: Array<{
    fillId: string;
    priceAtoms: number;
    quantity: number;
    grossAtoms: number;
  }>;
}

export interface UploadAvatarResponse {
  avatarUrl: string;
}

export class BrowserApiError extends Error {
  constructor(
    message: string,
    public readonly status: number,
    public readonly code?: string,
  ) {
    super(message);
    this.name = "BrowserApiError";
  }
}

export function browserApiPath(path: string): string {
  return `${browserApiBaseUrl}${path.startsWith("/") ? path : `/${path}`}`;
}

export function googleOAuthStartPath(source: "login" | "register"): string {
  const query = new URLSearchParams({ returnUrl: "/portfolio", source });
  return browserApiPath(`/auth/google/start?${query.toString()}`);
}

async function readError(response: Response): Promise<BrowserApiError> {
  let payload: ErrorPayload | null = null;
  try {
    payload = await response.json() as ErrorPayload;
  } catch {
    // A status-specific message below is more useful than a JSON parse error.
  }
  const code = payload?.error;
  const message = payload?.detail
    ?? payload?.title
    ?? (response.status === 401 ? "Неверная почта или пароль." : "Не удалось выполнить запрос. Попробуйте ещё раз.");
  return new BrowserApiError(message, response.status, code);
}

export async function getCsrfToken(): Promise<CsrfResponse> {
  const response = await fetch(browserApiPath("/auth/csrf"), {
    method: "GET",
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json" },
  });
  if (!response.ok) throw await readError(response);
  return response.json() as Promise<CsrfResponse>;
}

export async function getCurrentUser(): Promise<AuthenticatedUser> {
  const response = await fetch(browserApiPath("/auth/me"), {
    method: "GET",
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json" },
  });
  if (!response.ok) throw await readError(response);
  return response.json() as Promise<AuthenticatedUser>;
}

async function requestWithCsrf<T>(method: "POST" | "PUT" | "DELETE", path: string, body?: unknown): Promise<T> {
  const csrf = await getCsrfToken();
  const headers: Record<string, string> = {
    Accept: "application/json",
    [csrf.header]: csrf.token,
  };
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const response = await fetch(browserApiPath(path), {
    method,
    credentials: "include",
    cache: "no-store",
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  if (!response.ok) throw await readError(response);
  if (response.status === 204) return undefined as T;
  const responseText = await response.text();
  return responseText ? JSON.parse(responseText) as T : undefined as T;
}

function postWithCsrf<T>(path: string, body: unknown): Promise<T> {
  return requestWithCsrf<T>("POST", path, body);
}

export function login(input: { email: string; password: string }): Promise<AuthenticatedUser> {
  return postWithCsrf<AuthenticatedUser>("/auth/login", input);
}

export function register(input: { email: string; handle: string; displayName: string; password: string }): Promise<AuthenticatedUser> {
  return postWithCsrf<AuthenticatedUser>("/auth/register", input);
}

export function logout(): Promise<void> {
  return requestWithCsrf<void>("POST", "/auth/logout");
}

export function updateAccountProfile(input: { displayName: string; bio: string; isPublic: boolean }): Promise<void> {
  return requestWithCsrf<void>("PUT", "/account/profile", input);
}

export async function uploadAccountAvatar(file: File): Promise<UploadAvatarResponse> {
  const csrf = await getCsrfToken();
  const form = new FormData();
  form.append("file", file);
  const response = await fetch(browserApiPath("/account/avatar"), {
    method: "POST",
    credentials: "include",
    cache: "no-store",
    headers: {
      Accept: "application/json",
      [csrf.header]: csrf.token,
    },
    body: form,
  });
  if (!response.ok) throw await readError(response);
  const payload = await response.json() as UploadAvatarResponse;
  if (!payload.avatarUrl) throw new BrowserApiError("Сервер не вернул адрес загруженного аватара.", 502);
  return payload;
}

export function cancelAccountOrder(orderId: string): Promise<{ orderId: string; status: string }> {
  return requestWithCsrf<{ orderId: string; status: string }>("DELETE", `/orders/${encodeURIComponent(orderId)}`);
}

export function placeOrder(input: PlaceOrderInput): Promise<PlaceOrderResponse> {
  const limitPriceAtoms = Math.round(input.priceVusd * 10_000);
  if (!Number.isSafeInteger(input.quantity) || input.quantity <= 0) {
    throw new BrowserApiError("Количество контрактов должно быть положительным целым числом.", 400, "invalid_quantity");
  }
  if (!Number.isInteger(limitPriceAtoms) || limitPriceAtoms < 100 || limitPriceAtoms > 9_900) {
    throw new BrowserApiError("Цена контракта должна быть от 0,01 до 0,99 VUSD.", 400, "invalid_price");
  }
  if (limitPriceAtoms * input.quantity > 25 * 10_000) {
    throw new BrowserApiError("Максимальная стоимость одной заявки в пилоте — 25 VUSD.", 400, "order_limit_exceeded");
  }
  return postWithCsrf<PlaceOrderResponse>("/orders", {
    marketId: input.marketId,
    outcomeId: input.outcomeId,
    side: input.side === "buy" ? "Buy" : "Sell",
    timeInForce: input.timeInForce === "GTC" ? "GoodTillCancelled" : "ImmediateOrCancel",
    limitPriceAtoms,
    quantity: input.quantity,
    clientOrderId: input.clientOrderId ?? crypto.randomUUID(),
  });
}
