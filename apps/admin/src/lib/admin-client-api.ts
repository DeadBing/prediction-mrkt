import type {
  AdminActionInput,
  CategoryOption,
  CreateEventInput,
  CreateMarketInput,
  MarketLifecycleAction,
  MarketMakerConfigInput,
  MarketMakerResponse,
  ResolutionPreviewInput,
  ResolutionPreviewResult,
} from "./admin-types";

interface CsrfResponse {
  token: string;
  header: string;
}

export class AdminClientApiError extends Error {
  constructor(
    public readonly status: number,
    message: string,
  ) {
    super(message);
    this.name = "AdminClientApiError";
  }
}

const adminErrorMessages: Record<string, string> = {
  admin_reason_required: "Укажите содержательную причину",
  admin_cannot_be_blocked: "Учётную запись администратора нельзя заблокировать",
  category_not_found: "Категория не найдена",
  event_not_found: "Событие не найдено",
  unknown_lifecycle_action: "Неизвестное lifecycle-действие",
  market_must_be_closed: "Перед решением рынок должен быть закрыт",
  resolution_already_exists: "Для рынка уже создано решение",
  invalid_winner: "Выбран недопустимый победивший исход",
  second_admin_required: "Подтвердить решение должен другой администратор",
  market_maker_runtime_disabled: "System MM отключён конфигурацией запуска",
  system_market_maker_account_required: "Требуется системный аккаунт маркет-мейкера",
  system_account_is_immutable: "Системный аккаунт этой конфигурации изменить нельзя",
  empty_file: "Файл пуст",
};

const adminDetailMessages: Record<string, string> = {
  "Image exceeds the 5 MiB limit.": "Изображение превышает лимит 5 МиБ",
  "Only JPEG, PNG and WebP images are supported.": "Поддерживаются только JPEG, PNG и WebP.",
  "Source symbol is required.": "Не указан символ источника",
};

const readError = async (response: Response, fallback: string) => {
  try {
    const body = (await response.json()) as { title?: string; detail?: string; error?: string };
    if (body.error && adminErrorMessages[body.error]) return adminErrorMessages[body.error];
    if (body.detail && adminDetailMessages[body.detail]) return adminDetailMessages[body.detail];
    if (body.title && adminDetailMessages[body.title]) return adminDetailMessages[body.title];
    return fallback;
  } catch {
    return fallback;
  }
};

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const headers = new Headers(init?.headers);
  if (!headers.has("Accept")) headers.set("Accept", "application/json");
  const response = await fetch(path, {
    ...init,
    credentials: "include",
    cache: "no-store",
    headers,
  });

  if (!response.ok) {
    if (typeof window !== "undefined" && (response.status === 401 || response.status === 403)) {
      window.dispatchEvent(new CustomEvent("puls:admin-auth-error", { detail: { status: response.status } }));
    }
    throw new AdminClientApiError(response.status, await readError(response, "Не удалось выполнить запрос к API"));
  }

  if (response.status === 204) return undefined as T;
  const body = await response.text();
  if (!body) return undefined as T;
  try {
    return JSON.parse(body) as T;
  } catch {
    return body as T;
  }
}

async function csrfRequest<T>(path: string, init: RequestInit): Promise<T> {
  const csrf = await request<CsrfResponse>("/api/auth/csrf");
  if (!csrf.token) throw new AdminClientApiError(500, "API не вернул CSRF-токен");

  const headers = new Headers(init.headers);
  headers.set(csrf.header || "X-CSRF-TOKEN", csrf.token);
  if (!(init.body instanceof FormData)) headers.set("Content-Type", "application/json");

  return request<T>(path, {
    ...init,
    headers,
  });
}

export const getCategories = () => request<CategoryOption[]>("/api/catalog/categories");

export const getMarketOutcomes = (marketId: string) =>
  request<{ outcomes: Array<{ outcomeId: string; title: string; initialProbabilityBps: number }> }>(`/api/markets/${encodeURIComponent(marketId)}`);

export const createEvent = (input: CreateEventInput) =>
  csrfRequest<{ id: string }>("/api/admin/events", { method: "POST", body: JSON.stringify(input) });

export const uploadEventImage = (eventId: string, file: File) => {
  const form = new FormData();
  form.append("file", file, file.name);
  return csrfRequest<unknown>(`/api/admin/events/${encodeURIComponent(eventId)}/image`, { method: "POST", body: form });
};

export const createMarket = (input: CreateMarketInput) =>
  csrfRequest<{ id: string }>("/api/admin/markets", { method: "POST", body: JSON.stringify(input) });

export const changeMarketLifecycle = (marketId: string, action: MarketLifecycleAction, input: AdminActionInput) =>
  csrfRequest<{ id: string; status: string }>(`/api/admin/markets/${encodeURIComponent(marketId)}/lifecycle/${action}`, {
    method: "POST",
    body: JSON.stringify(input),
  });

export const previewResolution = (marketId: string, input: ResolutionPreviewInput) =>
  csrfRequest<ResolutionPreviewResult>(`/api/admin/markets/${encodeURIComponent(marketId)}/resolution-preview`, {
    method: "POST",
    body: JSON.stringify(input),
  });

export const confirmResolution = (resolutionId: string) =>
  csrfRequest<{ id: string; resolutionStatus: string; marketStatus: string }>(`/api/admin/resolutions/${encodeURIComponent(resolutionId)}/confirm`, {
    method: "POST",
    body: "{}",
  });

export const changeUserBlock = (userId: string, action: "block" | "unblock", input: AdminActionInput) =>
  csrfRequest<void>(`/api/admin/users/${encodeURIComponent(userId)}/${action}`, {
    method: "POST",
    body: JSON.stringify(input),
  });

export const getMarketMaker = (marketId: string) =>
  request<MarketMakerResponse>(`/api/admin/markets/${encodeURIComponent(marketId)}/market-maker`);

export const updateMarketMaker = (marketId: string, input: MarketMakerConfigInput) =>
  csrfRequest<unknown>(`/api/admin/markets/${encodeURIComponent(marketId)}/market-maker`, {
    method: "PUT",
    body: JSON.stringify(input),
  });

export const setMarketMakerKillSwitch = (marketId: string, active: boolean) =>
  csrfRequest<unknown>(`/api/admin/markets/${encodeURIComponent(marketId)}/market-maker/kill-switch`, {
    method: "POST",
    body: JSON.stringify({ active }),
  });
