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
  MarketMakerRefreshResult,
  MarketMakerCapitalSnapshot,
  MarketMakerCapitalRequest,
  MarketMakerCapitalProposal,
  NaturalActivationInput,
  NaturalActivationResult,
  ResolutionPreviewInput,
  ResolutionPreviewResult,
  ResolutionCorrectionPreviewInput,
  ResolutionCorrectionResult,
  ResolutionCorrectionSummary,
  ResolutionIncidentSummary,
  WhiteLabelAsset,
  WhiteLabelColorSchemeInput,
  WhiteLabelSummary,
  WhiteLabelUpdateInput,
  WhiteLabelVisibilityResult,
} from "./admin-types";
import { mapMarketMakingSnapshot, mmErrorMessages, type BackendMarketMakingSnapshot, type MarketMakingUpdate } from "./market-making";
import { tradingFeeErrorMessages, type TradingFeeSnapshot, type TradingFeeUpdate } from "./trading-fees";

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
  ...tradingFeeErrorMessages,
  mm_settings_invalid: "Проверьте лимиты, категории и параметры котировок.",
  mm_settings_revision_conflict: "Настройки изменены другим администратором. Обновите данные.",
  mm_super_admin_required: "Изменять Market Making может только SUPER_ADMIN.",
  mm_activation_confirmation_required: "Подтвердите включение Market Making.",
  mm_risk_increase_confirmation_required: "Подтвердите увеличение лимитов риска.",
  operations_invalid_input: "Проверьте заполнение полей",
  operations_invalid_filter: "Проверьте фильтры и диапазон дат",
  operations_invalid_country: "Укажите двухбуквенный код страны",
  operations_invalid_phone: "Телефон должен быть в международном формате",
  operations_invalid_document: "Нужен PDF, PNG или JPEG до 5 МБ с действующим сроком",
  operations_invalid_transition: "Статус изменился или действие недоступно. Обновите данные.",
  operations_self_review_forbidden: "Нельзя проверять собственный документ",
  operations_revision_conflict: "Данные изменены другим оператором. Обновите страницу.",
  operations_duplicate_request: "Идентификатор запроса уже использован. Обновите данные.",
  operations_invalid_amount: "Укажите положительную сумму с точностью до четырёх знаков",
  operations_invalid_threshold: "Порог должен быть положительным целым числом",
  payment_provider_not_configured: "Платёжный провайдер не подключён. Исполнение недоступно.",
  admin_reason_required: "Укажите содержательную причину",
  csrf_validation_failed: "Сессия формы устарела. Обновите страницу и повторите действие.",
  admin_cannot_be_blocked: "Учётную запись администратора нельзя заблокировать",
  user_not_found: "Пользователь не найден",
  user_blocked: "Перед назначением администратора разблокируйте пользователя",
  admin_password_login_required: "Для назначения нужен аккаунт с email и паролем. Вход администраторов через Google недоступен.",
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
  football_match_automation_only: "Футбольные рынки создаются только автоматикой как целая группа из трёх исходов матча.",
  football_match_group_lifecycle_required: "Рынками футбольного матча можно управлять только целой группой из трёх исходов.",
  football_match_group_resolution_required: "Футбольный рынок разрешается только автоматикой целой группой из трёх исходов.",
  football_match_group_correction_required: "Футбольный рынок исправляется только целой группой из трёх исходов.",
  economic_release_group_correction_required: "Экономический релиз исправляется только целой группой из трёх вариантов.",
  natural_city_time_zone_unavailable: "Часовой пояс города недоступен на этом хосте, город нельзя активировать",
  unknown_event_type: "Неизвестный тип события",
  market_maker_runtime_disabled: "System MM отключён конфигурацией запуска",
  mm_capital_approval_required: "Сначала подтвердите риск-капитал как SUPER_ADMIN",
  mm_capital_settings_require_approval: "Изменение параметров требует нового согласования капитала",
  mm_capital_second_admin_required: "Изменять Market Making может только SUPER_ADMIN.",
  mm_capital_proposal_stale: "Предложение заменено или бюджет уже изменился. Обновите данные.",
  mm_capital_proposal_conflict: "Идентификатор предложения уже использован с другими параметрами",
  mm_capital_proposal_not_found: "Предложение капитала не найдено",
  mm_capital_invalid_proposal: "Проверьте капитал, лимит потерь, полные наборы и причину",
  mm_capital_pilot_disabled: "Для финансирования включите пилот и задайте общий лимит риска",
  mm_capital_pilot_limit_exceeded: "Превышен общий лимит риска пилота",
  mm_capital_risk_limit: "Достигнут лимит потерь по худшему исходу",
  mm_quote_lease_expired: "Нет свежего подтверждения Worker",
  mm_fair_value_required: "Укажите источник, вероятности и срок оценки до 15 минут",
  mm_fair_value_expired: "Срок оценки MM истёк",
  mm_family_not_allowed: "MM доступен только для ManualBinary",
  mm_switch_reason_required: "Укажите причину переключения MM: от 5 до 1000 символов",
  mm_capital_market_closed: "Финансирование доступно только в торговом окне рынка",
  mm_capital_cannot_withdraw: "Досрочное изъятие капитала и повторное финансирование рассчитанного рынка недоступны",
  mm_capital_insufficient_funds: "Недостаточно средств Treasury или свободного капитала для полных наборов",
  mm_capital_account_mismatch: "Кошелёк MM не соответствует согласованному бюджету",
  mm_capital_provisioning_required: "Перед финансированием опубликуйте рынок с обеспечением",
  mm_capital_reservations_remain: "В кошельке MM остались позиции или резервы, требующие сверки",
  mm_capital_admin_required: "Для согласования нужны действующие аккаунты администраторов",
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
  whitelabel_host_taken: "Этот домен уже привязан к другому бренду",
  whitelabel_default_cannot_be_disabled: "Бренд по умолчанию нельзя отключить",
  whitelabel_cannot_return_to_draft: "Опубликованный бренд нельзя вернуть в черновик",
  unknown_whitelabel_status: "Неизвестный статус бренда",
  unknown_colorscheme_mode: "Неизвестный режим палитры",
  colorscheme_palette_required: "Заполните все цвета палитры",
  colorscheme_token_invalid: "Дополнительный цвет палитры задан неверно",
  colorscheme_too_many_tokens: "Слишком много дополнительных цветов палитры",
};

export const getMarketMaking = async () => mapMarketMakingSnapshot(await request<BackendMarketMakingSnapshot>("/api/admin/market-making"));
export const getTradingFees = () => request<TradingFeeSnapshot>("/api/admin/trading-fees");
export const updateTradingFees = (input: TradingFeeUpdate) => csrfRequest<TradingFeeSnapshot>("/api/admin/trading-fees", { method: "PUT", body: JSON.stringify(input) });
export const updateMarketMaking = async (input: MarketMakingUpdate) => mapMarketMakingSnapshot(await csrfRequest<BackendMarketMakingSnapshot>("/api/admin/market-making", { method: "PUT", body: JSON.stringify(input) }));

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
  "An economic-release market is corrected only as a whole group of three variants.":
    "Экономический релиз исправляется только целой группой из трёх вариантов.",
  "A football-match market is corrected only as a whole group of three variants.":
    "Футбольный рынок исправляется только целой группой из трёх исходов.",
  "Exactly one Treasury wallet is required for resolution compensation.": "Для компенсации должен быть настроен ровно один кошелёк казначейства",
  "Treasury balance is insufficient for resolution compensation.": "В казначействе недостаточно средств для компенсации",
  "White label asset URL is too long.": "Адрес файла бренда слишком длинный",
  "White label support email is invalid.": "Email поддержки указан неверно",
  "White label locale must be ru or en.": "Язык бренда должен быть ru или en",
  "A published white label must keep a host.": "У опубликованного бренда должен оставаться домен",
};

const readError = async (response: Response, fallback: string) => {
  try {
    const body = (await response.json()) as { title?: string; detail?: string; error?: string };
    if (body.error && (body.error.startsWith("mm_") || body.error === "market_maker_runtime_disabled")) {
      return (body.detail ?? body.error).split(";").map((code) => mmErrorMessages[code.trim()] ?? adminErrorMessages[code.trim()] ?? code.trim()).join(" ");
    }
    if (body.error && adminErrorMessages[body.error]) return adminErrorMessages[body.error];
    if (body.detail && adminErrorMessages[body.detail]) return adminErrorMessages[body.detail];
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
export const clientOperation = <T,>(resource: string, body: object | FormData, method = "POST") =>
  csrfRequest<T>(`/api/admin/clients/${resource}`, { method, body: body instanceof FormData ? body : JSON.stringify(body) });
export const readClientOperation = <T,>(resource: string) => request<T>(`/api/admin/clients/${resource}`);

export const getMarketOutcomes = (marketId: string) =>
  request<{ outcomes: Array<{ outcomeId: string; title: string; initialProbabilityBps: number }> }>(`/api/markets/${encodeURIComponent(marketId)}`);

export const createEvent = (input: CreateEventInput) =>
  csrfRequest<{ id: string }>("/api/admin/events", { method: "POST", body: JSON.stringify(input) });

export const uploadEventImage = (eventId: string, file: File) => {
  const form = new FormData();
  form.append("file", file, file.name);
  return csrfRequest<unknown>(`/api/admin/events/${encodeURIComponent(eventId)}/image`, { method: "POST", body: form });
};

export const getWhiteLabel = (id: string) =>
  request<WhiteLabelSummary>(`/api/admin/whitelabels/${encodeURIComponent(id)}`);

export const updateWhiteLabel = (id: string, input: WhiteLabelUpdateInput) =>
  csrfRequest<void>(`/api/admin/whitelabels/${encodeURIComponent(id)}`, { method: "PUT", body: JSON.stringify(input) });

export const saveWhiteLabelColorScheme = (id: string, input: WhiteLabelColorSchemeInput) =>
  csrfRequest<{ created: boolean }>(`/api/admin/whitelabels/${encodeURIComponent(id)}/colorschemes`, {
    method: "POST",
    body: JSON.stringify(input),
  });

/** Switches a brand on or off the site. Idempotent; the default brand cannot be switched off. */
export const setWhiteLabelVisibility = (id: string, action: "enable" | "disable") =>
  csrfRequest<WhiteLabelVisibilityResult>(`/api/admin/whitelabels/${encodeURIComponent(id)}/${action}`, {
    method: "POST",
    body: "{}",
  });

/** Stores the file and returns its URL; the brand only changes when that URL is saved with `updateWhiteLabel`. */
export const uploadWhiteLabelMedia = (id: string, asset: WhiteLabelAsset, file: File) => {
  const form = new FormData();
  form.append("file", file, file.name);
  return csrfRequest<{ mediaUrl: string }>(`/api/admin/whitelabels/${encodeURIComponent(id)}/media/${asset}`, {
    method: "POST",
    body: form,
  });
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

export const promoteUserToAdmin = (userId: string, input: AdminActionInput) =>
  csrfRequest<{ id: string; role: "Admin"; changed: boolean }>(`/api/admin/users/${encodeURIComponent(userId)}/promote-admin`, {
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

export const setNaturalCityActive = (code: string, input: NaturalActivationInput) =>
  csrfRequest<NaturalActivationResult>(`/api/admin/natural/cities/${encodeURIComponent(code)}`, {
    method: "PUT",
    body: JSON.stringify(input),
  });

export const getMarketMaker = (marketId: string) =>
  request<MarketMakerResponse>(`/api/admin/markets/${encodeURIComponent(marketId)}/market-maker`);

export const marketMakerErrorMessage = (code: string) => mmErrorMessages[code] ?? adminErrorMessages[code] ?? "Настройки сохранены, но котирование остановлено с ошибкой.";
export const getMarketMakerCapital = (marketId: string) =>
  request<MarketMakerCapitalSnapshot>(`/api/admin/markets/${encodeURIComponent(marketId)}/market-maker/capital`);
export const proposeMarketMakerCapital = (marketId: string, input: MarketMakerCapitalRequest) =>
  csrfRequest<MarketMakerCapitalProposal>(`/api/admin/markets/${encodeURIComponent(marketId)}/market-maker/capital/proposals`, {
    method: "POST", body: JSON.stringify(input),
  });
export const confirmMarketMakerCapital = (marketId: string, proposalId: string) =>
  csrfRequest<MarketMakerCapitalProposal>(`/api/admin/markets/${encodeURIComponent(marketId)}/market-maker/capital/proposals/${encodeURIComponent(proposalId)}/confirm`, {
    method: "POST", body: "{}",
  });

export const updateMarketMaker = (marketId: string, input: MarketMakerConfigInput) =>
  csrfRequest<MarketMakerRefreshResult>(`/api/admin/markets/${encodeURIComponent(marketId)}/market-maker`, {
    method: "PUT",
    body: JSON.stringify(input),
  });

export const setMarketMakerKillSwitch = (marketId: string, active: boolean, reason?: string) =>
  csrfRequest<MarketMakerRefreshResult>(`/api/admin/markets/${encodeURIComponent(marketId)}/market-maker/kill-switch`, {
    method: "POST",
    body: JSON.stringify({ active, reason }),
  });
