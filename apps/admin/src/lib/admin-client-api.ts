import type {
  AdminDispute,
  AdminActionInput,
  CategoryOption,
  CreateEventInput,
  CreateMarketInput,
  DisputeDecisionResult,
  MarketLifecycleAction,
  MarketMakerConfigInput,
  MarketMakerResponse,
  NaturalActivationInput,
  NaturalActivationResult,
  NaturalEarthquakeResolutionPreviewInput,
  NaturalOccurrenceResolutionResult,
  NaturalWeatherResolutionPreviewInput,
  ResolutionPreviewInput,
  ResolutionPreviewResult,
  ResolutionCorrectionPreviewInput,
  ResolutionCorrectionResult,
  ResolutionCorrectionSummary,
  ResolutionIncidentSummary,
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
  economic_release_group_resolution_required: "Экономический релиз рассчитывается автоматически только целой группой",
  economic_release_group_lifecycle_required: "Рынками экономического релиза можно управлять только целой группой",
  economic_release_automation_only: "Рынки экономического релиза создаются только автоматикой целой группой",
  natural_market_automation_only: "Рынки природных событий создаются только автоматикой целой группой",
  natural_market_lifecycle_automation_only: "Жизненным циклом рынков природных событий управляет только автоматика",
  natural_market_resolution_automation_only: "Рынки природных событий рассчитываются только автоматикой по данным источника",
  price_direction_automation_only: "Ценовые рынки создаются только автоматикой с зафиксированным strike",
  observation_in_progress: "Наблюдение ещё не закончено, рынок нельзя закрыть",
  resolution_not_due: "Решение ещё рано: граница наблюдения не наступила",
  market_not_open: "Приостановить можно только открытый рынок",
  market_not_suspended: "Возобновить можно только приостановленный рынок",
  market_already_closed: "Приостановленный рынок нельзя возобновить после закрытия",
  natural_occurrence_not_stalled: "Вручную разрешить можно только застрявшее природное событие",
  natural_observation_required: "Укажите подтверждённое наблюдение для застрявшего события",
  natural_occurrence_resolution_not_proposed: "Сначала другой администратор должен предложить решение",
  natural_occurrence_resolution_incomplete: "Предложение по обеим сторонам события ещё не готово к подтверждению",
  natural_occurrence_incomplete: "Природное событие должно владеть ровно двумя рынками",
  natural_city_time_zone_unavailable: "Часовой пояс города недоступен на этом хосте, город нельзя активировать",
  unknown_event_type: "Неизвестный тип события",
  market_maker_runtime_disabled: "System MM отключён конфигурацией запуска",
  system_market_maker_account_required: "Требуется системный аккаунт маркет-мейкера",
  system_account_is_immutable: "Системный аккаунт этой конфигурации изменить нельзя",
  empty_file: "Файл пуст",
  invalid_dispute_reason: "Укажите содержательную причину решения",
  dispute_not_found: "Спор не найден",
  dispute_already_decided: "Спор уже рассмотрен другим администратором",
  admin_required: "Для решения спора нужна роль администратора",
  admin_decision_conflict: "Администратор не может рассматривать собственный спор",
  bond_reserve_inconsistent: "Резерв залога спора не согласован с кошельком",
  treasury_configuration_invalid: "Казначейство не настроено для списания отклонённого залога",
  resolution_correction_not_found: "Коррекция решения не найдена",
  resolution_incident_not_found: "Инцидент решения не найден",
  resolution_correction_already_proposed: "Для рынка уже ожидает подтверждения другая коррекция",
  resolution_incident_not_open: "Инцидент уже закрыт или относится к другой revision",
  resolution_correction_not_proposed: "Correction proposal уже обработан другим администратором",
  resolution_correction_conflict: "Текущее состояние рынка или baseline не допускает эту коррекцию",
  resolution_treasury_configuration_invalid: "Для компенсации должен быть настроен ровно один кошелёк казначейства",
  resolution_treasury_insufficient: "В казначействе недостаточно средств для полной компенсации",
  resolution_financial_state_unavailable: "Финансовое состояние correction workflow требует сверки",
  platform_safe_stop_active: "Platform safe-stop активен; подтверждение выплаты временно заблокировано",
  platform_safety_unavailable: "Состояние platform safety недоступно; финансовая операция заблокирована",
  invalid_resolution_correction: "Проверьте параметры, evidence и источник correction proposal",
};

const adminDetailMessages: Record<string, string> = {
  "Image exceeds the 5 MiB limit.": "Изображение превышает лимит 5 МиБ",
  "Only JPEG, PNG and WebP images are supported.": "Поддерживаются только JPEG, PNG и WebP.",
  "Only JPEG, PNG, WebP and GIF images are supported.": "Поддерживаются только JPEG, PNG, WebP и GIF.",
  "Source symbol is required.": "Не указан символ источника",
  "Market is not in a correctable resolution state.": "Рынок находится в статусе, где коррекция недоступна",
  "A confirmed baseline resolution is required.": "Для коррекции требуется подтверждённое исходное решение",
  "Resolution incident was not found.": "Инцидент решения не найден",
  "Resolution incident is not open for this market baseline.": "Инцидент уже закрыт или относится к другому решению рынка",
  "The market already has a proposed resolution correction.": "Для рынка уже ожидает подтверждения другая коррекция",
  "Winning outcome does not belong to the market.": "Выбранный исход не относится к этому рынку",
  "A void correction cannot name a winning outcome.": "Void-коррекция не может одновременно указывать победивший исход",
  "Correction evidence must be a JSON object.": "Evidence коррекции должен быть JSON-объектом",
  "Correction source URL must be an absolute HTTP(S) URL without credentials.": "Источник должен быть абсолютным HTTP(S) URL без логина и пароля",
  "Resolution correction was not found.": "Коррекция решения не найдена",
  "Only a proposed resolution correction can be confirmed.": "Подтвердить можно только предложенную коррекцию",
  "Only a proposed correction can be confirmed.": "Подтвердить можно только предложенную коррекцию",
  "Only a proposed correction can be rejected.": "Отклонить можно только предложенную коррекцию",
  "A different administrator must confirm the correction.": "Коррекцию должен подтвердить другой администратор",
  "Exactly one Treasury wallet is required for resolution compensation.": "Для компенсации должен быть настроен ровно один кошелёк казначейства",
  "Treasury balance is insufficient for resolution compensation.": "В казначействе недостаточно средств для компенсации",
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

export const getAdminDisputes = () =>
  request<AdminDispute[]>("/api/admin/disputes?take=100");

export const decideDispute = (disputeId: string, decision: "accept" | "reject", reason: string) =>
  csrfRequest<DisputeDecisionResult>(`/api/admin/disputes/${encodeURIComponent(disputeId)}/${decision}`, {
    method: "POST",
    body: JSON.stringify({ reason }),
  });

export const getAdminResolutionIncidents = () =>
  request<ResolutionIncidentSummary[]>("/api/admin/resolution-incidents?status=Open&take=100");

export const getAdminResolutionCorrections = () =>
  request<ResolutionCorrectionSummary[]>("/api/admin/resolution-corrections?status=Proposed&take=100");

export const proposeResolutionCorrection = (marketId: string, input: ResolutionCorrectionPreviewInput) =>
  csrfRequest<ResolutionCorrectionResult>(`/api/admin/markets/${encodeURIComponent(marketId)}/resolution-corrections/preview`, {
    method: "POST",
    body: JSON.stringify(input),
  });

export const confirmResolutionCorrection = (correctionId: string) =>
  csrfRequest<ResolutionCorrectionResult>(`/api/admin/resolution-corrections/${encodeURIComponent(correctionId)}/confirm`, {
    method: "POST",
    body: "{}",
  });

export const rejectResolutionCorrection = (correctionId: string) =>
  csrfRequest<ResolutionCorrectionResult>(`/api/admin/resolution-corrections/${encodeURIComponent(correctionId)}/reject`, {
    method: "POST",
    body: "{}",
  });

export const changeUserBlock = (userId: string, action: "block" | "unblock", input: AdminActionInput) =>
  csrfRequest<void>(`/api/admin/users/${encodeURIComponent(userId)}/${action}`, {
    method: "POST",
    body: JSON.stringify(input),
  });

/**
 * Activation only decides whether the next occurrence opens markets: occurrences that already exist keep running to
 * settlement, so a deactivation never strands participant exposure.
 */
export const setNaturalCountryActive = (code: string, input: NaturalActivationInput) =>
  csrfRequest<NaturalActivationResult>(`/api/admin/natural/countries/${encodeURIComponent(code)}`, {
    method: "PUT",
    body: JSON.stringify(input),
  });

export const previewNaturalEarthquakeResolution = (
  occurrenceId: string,
  input: NaturalEarthquakeResolutionPreviewInput,
) =>
  csrfRequest<NaturalOccurrenceResolutionResult>(
    `/api/admin/natural/earthquakes/${encodeURIComponent(occurrenceId)}/resolution-preview`,
    { method: "POST", body: JSON.stringify(input) },
  );

export const confirmNaturalEarthquakeResolution = (occurrenceId: string) =>
  csrfRequest<NaturalOccurrenceResolutionResult>(
    `/api/admin/natural/earthquakes/${encodeURIComponent(occurrenceId)}/resolution-confirm`,
    { method: "POST", body: "{}" },
  );

export const previewNaturalWeatherResolution = (
  occurrenceId: string,
  input: NaturalWeatherResolutionPreviewInput,
) =>
  csrfRequest<NaturalOccurrenceResolutionResult>(
    `/api/admin/natural/weather/${encodeURIComponent(occurrenceId)}/resolution-preview`,
    { method: "POST", body: JSON.stringify(input) },
  );

export const confirmNaturalWeatherResolution = (occurrenceId: string) =>
  csrfRequest<NaturalOccurrenceResolutionResult>(
    `/api/admin/natural/weather/${encodeURIComponent(occurrenceId)}/resolution-confirm`,
    { method: "POST", body: "{}" },
  );

export const setNaturalCityActive = (code: string, input: NaturalActivationInput) =>
  csrfRequest<NaturalActivationResult>(`/api/admin/natural/cities/${encodeURIComponent(code)}`, {
    method: "PUT",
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
