import { safeAssetUrl, safeBrandAssets } from "../../../shared/asset-url";
import type {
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
  WhiteLabelAsset,
  WhiteLabelColorSchemeInput,
  WhiteLabelSummary,
  WhiteLabelUpdateInput,
  WhiteLabelVisibilityResult,
} from "./admin-types";
import { mapMarketMakingSnapshot, mmErrorMessages, type BackendMarketMakingSnapshot, type MarketMakingUpdate } from "./market-making";
import { tradingFeeErrorMessages, type TradingFeeSnapshot, type TradingFeeUpdate } from "./trading-fees";
import { automaticErrorMessages, type AutomaticSnapshot, type AutomaticSettingsRequest, type AutomaticFundingRequest, type AutomaticHistoryPage, type AutomaticLossStopResetRequest } from "./automatic-market-making";
import { browserSelectedWhiteLabel, withWhiteLabelFilter } from "./white-label-scope";

interface CsrfResponse {
  token: string;
  header: string;
}

export const isMeaningfulReason = (value: string, maximumLength = 500) => {
  const normalized = value.trim();
  return normalized.length >= 5 && normalized.length <= maximumLength && (normalized.match(/[\p{L}\p{N}]/gu)?.length ?? 0) >= 3;
};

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
  group_review_changed: "Состав группы или данные изменились. Проверьте новое предложение.",
  group_review_closed: "Группа сейчас недоступна для пересмотра.",
  group_review_invalid: "Проверьте основание, числовое значение и ссылку на публикацию.",
  group_review_catalogue_unavailable: "Итоговый каталог пока не прошёл двойную проверку.",
  invalid_football_protocol: "Укажите счёт и HTTPS-ссылку на официальный протокол.",
  football_protocol_closed: "Протокол уже изменён или матч ещё недоступен для ручного результата.",
  football_protocol_required: "Для расчёта трёх рынков два разных администратора должны подтвердить счёт за 90 минут по официальному протоколу матча.",
  ...tradingFeeErrorMessages,
  invalid_asset_url: "Проверьте адрес изображения.",
  brand_asset_expired: "Срок хранения загруженного изображения истёк. Загрузите файл ещё раз.",
  platform_markets_required: "Каталог платформы должен оставаться включённым.",
  operations_self_review: "Собственный документ должен проверить другой администратор.",
  platform_safe_stop: "Операция отложена до восстановления платформы.",
  admin_duplicate: "Администратор с такой почтой уже существует.",
  colorscheme_duplicate_mode: "Цветовая схема для этого режима уже существует.",
  invalid_dispute_status: "Недопустимый статус спора.",
  invalid_market_template: "Неизвестный шаблон рынка.",
  observation_in_progress: "Период наблюдения продолжается.",
  operations_invalid_cursor: "Обновите страницу для продолжения просмотра.",
  operations_invalid_date: "Проверьте границы периода.",
  operations_invalid_user: "Проверьте идентификатор пользователя.",
  resolution_not_due: "Срок определения результата ещё не наступил.",
  resolution_already_exists: "Другой администратор уже сохранил предложение. Обновите очередь.",
  resolution_proposal_changed: "Предложение изменилось. Обновите очередь.",
  resolution_request_conflict: "Этот запрос уже относится к другой версии предложения.",
  resolution_request_invalid: "Не удалось определить запрос. Обновите очередь.",
  unknown_football_status: "Неизвестный статус футбольного матча.",
  unknown_occurrence_status: "Неизвестный статус наблюдения.",
  unknown_release_status: "Неизвестный статус публикации.",
  whitelabel_draft_limit_reached: "Достигнут предел черновиков бренда.",
  whitelabel_slug_taken: "Этот адрес бренда уже занят.",
  ...automaticErrorMessages,
  admin_email_taken: "Администратор с таким email уже существует.",
  admin_password_weak: "Пароль: минимум 10 символов, заглавная и строчная буквы, цифра и специальный знак.",
  admin_role_not_found: "Роль не найдена для этого White Label.",
  admin_role_platform_only: "Эта роль доступна только администраторам платформы.",
  admin_owner_super_admin_only: "Назначать и изменять владельца WL может только супер-админ.",
  admin_permission_escalation: "Нельзя выдать права, которых нет у вас.",
  admin_target_more_privileged: "Нельзя управлять администратором, у которого есть права, которых нет у вас.",
  admin_super_admin_protected: "Супер-админа может изменить только супер-админ.",
  admin_cannot_change_own_role: "Нельзя изменить собственную роль.",
  admin_cannot_change_own_status: "Нельзя заблокировать собственную учётную запись.",
  admin_role_in_use: "Роль назначена администраторам и не может быть удалена.",
  admin_role_name_taken: "Роль с таким названием уже существует.",
  admin_role_permissions_required: "Выберите хотя бы одно право.",
  admin_permission_unknown: "Неизвестное право доступа.",
  admin_permission_platform_only: "Права платформы нельзя выдать роли White Label.",
  admin_role_name_invalid: "Название роли: от 2 до 80 символов.",
  admin_display_name_invalid: "Имя: от 2 до 80 символов.",
  admin_email_invalid: "Укажите корректный email.",
  admin_status_invalid: "Неизвестный статус администратора.",
  admin_promotion_retired: "Клиентов больше нельзя назначать администраторами: создайте администратора в разделе «Администраторы».",
  white_label_not_found: "White Label не найден.",
  whitelabel_publication_super_admin_only: "Статус и домен White Label меняет только супер-админ.",
  catalog_access_platform_only: "Разрешать категории и события для WL может только администратор платформы.",
  catalog_access_forbidden: "Недостаточно прав для изменения доступных событий.",
  catalog_access_change_required: "Не выбрано изменение.",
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
  invalid_winner: "Выбран недопустимый победивший исход",
  invalid_resolution_evidence: "Доказательства решения должны быть JSON-объектом",
  invalid_resolution_source_url: "Источник решения должен быть абсолютной HTTP(S)-ссылкой без учётных данных",
  second_admin_required: "Подтвердить решение должен другой администратор",
  economic_release_group_resolution_required: "Экономический релиз рассчитывается автоматически только целой группой",
  economic_release_group_lifecycle_required: "Рынками экономического релиза можно управлять только целой группой",
  economic_release_automation_only: "Рынки экономического релиза создаются только автоматикой целой группой",
  natural_market_automation_only: "Рынки природных событий создаются только автоматикой целой группой",
  natural_market_lifecycle_automation_only: "Жизненным циклом рынков природных событий управляет только автоматика",
  natural_market_resolution_automation_only: "Рынки природных событий рассчитываются только автоматикой по данным источника",
  football_match_automation_only: "Футбольные рынки создаются только автоматикой как целая группа из трёх исходов матча.",
  football_match_group_lifecycle_required: "Рынками футбольного матча можно управлять только целой группой из трёх исходов.",
  football_match_group_resolution_required: "Результат определяется сразу для трёх рынков матча. Для ручного решения откройте официальный протокол на карточке рынка.",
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
export const getAutomaticMarketMaking = () => request<AutomaticSnapshot>("/api/admin/automatic-market-making");
export const updateAutomaticMarketMaking = (input: AutomaticSettingsRequest) => csrfRequest<AutomaticSnapshot>("/api/admin/automatic-market-making", { method: "PUT", body: JSON.stringify(input) });
export const resetAutomaticLossStop = (input: AutomaticLossStopResetRequest) => csrfRequest<AutomaticSnapshot>("/api/admin/automatic-market-making/loss-stops/reset", { method: "POST", body: JSON.stringify(input) });
export const fundAutomaticMarketMaking = (marketId: string, input: AutomaticFundingRequest) => csrfRequest<AutomaticSnapshot>(`/api/admin/automatic-market-making/markets/${encodeURIComponent(marketId)}/fund`, { method: "POST", body: JSON.stringify(input) });
export const getAutomaticHistory = (marketId = "", source = "", offset = 0, limit = 50) => {
  const query = new URLSearchParams({ offset: String(offset), limit: String(limit) });
  if (marketId) query.set("marketId", marketId);
  if (source) query.set("source", source);
  return request<AutomaticHistoryPage>(`/api/admin/automatic-market-making/history?${query}`);
};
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
    if (typeof window !== "undefined" && response.status === 401) {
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
  // Administrator requests use the administrator antiforgery token, bound to the administrator session.
  const csrf = await request<CsrfResponse>("/api/admin/auth/csrf");
  if (!csrf.token) throw new AdminClientApiError(500, "API не вернул CSRF-токен");

  const headers = new Headers(init.headers);
  headers.set(csrf.header || "X-CSRF-TOKEN", csrf.token);
  if (!(init.body instanceof FormData)) headers.set("Content-Type", "application/json");

  return request<T>(path, {
    ...init,
    headers,
  });
}

export const getCategories = () => request<CategoryOption[]>("/api/admin/categories");
export const clientOperation = <T,>(resource: string, body: object | FormData, method = "POST") =>
  csrfRequest<T>(`/api/admin/clients/${resource}`, { method, body: body instanceof FormData ? body : JSON.stringify(body) });
export const readClientOperation = <T,>(resource: string) => {
  const [path, query = ""] = resource.split("?");
  const scoped = withWhiteLabelFilter(query, browserSelectedWhiteLabel());
  return request<T>(`/api/admin/clients/${path}${scoped ? `?${scoped}` : ""}`);
};

export const getMarketOutcomes = (marketId: string) =>
  request<{ template: string; outcomes: Array<{ outcomeId: string; title: string; initialProbabilityBps: number }> }>(`/api/markets/${encodeURIComponent(marketId)}`);

export const createEvent = (input: CreateEventInput) =>
  csrfRequest<{ id: string }>("/api/admin/events", { method: "POST", body: JSON.stringify(input) });

export const uploadEventImage = (eventId: string, file: File) => {
  const form = new FormData();
  form.append("file", file, file.name);
  return csrfRequest<unknown>(`/api/admin/events/${encodeURIComponent(eventId)}/image`, { method: "POST", body: form });
};

export const getWhiteLabel = async (id: string) =>
  safeBrandAssets(await request<WhiteLabelSummary>(`/api/admin/whitelabels/${encodeURIComponent(id)}`));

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
export const uploadWhiteLabelMedia = async (id: string, asset: WhiteLabelAsset, file: File) => {
  const form = new FormData();
  form.append("file", file, file.name);
  const result = await csrfRequest<{ mediaUrl: string }>(`/api/admin/whitelabels/${encodeURIComponent(id)}/media/${asset}`, {
    method: "POST",
    body: form,
  });
  const mediaUrl = safeAssetUrl(result.mediaUrl);
  if (!mediaUrl) throw new AdminClientApiError(502, "Проверьте адрес изображения.");
  return { mediaUrl };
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

export const rejectResolution = (resolutionId: string, reason: string) =>
  csrfRequest<{ id: string; revision: number; reason: string; rejectedAt: string }>(
    `/api/admin/resolutions/${encodeURIComponent(resolutionId)}/reject`, {
      method: "POST", body: JSON.stringify({ reason }),
    });

export const decideDispute = (disputeId: string, decision: "accept" | "reject", reason: string) =>
  csrfRequest<DisputeDecisionResult>(`/api/admin/disputes/${encodeURIComponent(disputeId)}/${decision}`, {
    method: "POST",
    body: JSON.stringify({ reason }),
  });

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

export const changeLoginAccountBlock = (accountId: string, blocked: boolean, reason: string) =>
  csrfRequest<unknown>(`/api/admin/accounts/${encodeURIComponent(accountId)}/${blocked ? "block" : "unblock"}`, { method: "POST", body: JSON.stringify({ reason }) });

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
export const previewMarketMakerValuation = (marketId: string) =>
  csrfRequest<import("./admin-types").MarketMakerValuationPreview>(`/api/admin/markets/${encodeURIComponent(marketId)}/market-maker/valuation`, {
    method: "POST", body: "{}",
  });
export const proposeMarketMakerCapital = (marketId: string, input: MarketMakerCapitalRequest) =>
  csrfRequest<MarketMakerCapitalProposal>(`/api/admin/markets/${encodeURIComponent(marketId)}/market-maker/capital/proposals`, {
    method: "POST", body: JSON.stringify(input),
  });
export const confirmMarketMakerCapital = (marketId: string, proposalId: string) =>
  csrfRequest<MarketMakerCapitalProposal>(`/api/admin/markets/${encodeURIComponent(marketId)}/market-maker/capital/proposals/${encodeURIComponent(proposalId)}/confirm`, {
    method: "POST", body: "{}",
  });

export const refreshMarketMakerProposalValuation = (marketId: string, proposalId: string, input: MarketMakerCapitalRequest) =>
  csrfRequest<MarketMakerCapitalProposal>(`/api/admin/markets/${encodeURIComponent(marketId)}/market-maker/capital/proposals/${encodeURIComponent(proposalId)}/valuation`, {
    method: "POST", body: JSON.stringify(input),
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

// ---------------------------------------------------------------- Administrators & Permissions (ADR 0004)

export interface AdminPermissionDefinition { key: string; section: string; nameRu: string; nameEn: string; platformOnly: boolean }
export interface AdministratorRow {
  id: string; email: string; displayName: string; whiteLabelId: string; whiteLabelName: string; isPlatform: boolean;
  roleId: string; roleKey: string | null; roleName: string; isSuperAdmin: boolean; status: "Active" | "Disabled";
  createdAt: string; updatedAt: string; isSelf: boolean;
}
export interface AdminRoleRow {
  id: string; key: string | null; name: string; nameEn: string; isSystem: boolean; whiteLabelId: string | null;
  whiteLabelName: string | null; platformOnly: boolean; permissions: string[]; assignable: boolean;
}
export interface WhiteLabelOption {
  id: string; slug: string; name: string; status: string; disabledAt: string | null; host: string | null;
  isPlatform: boolean; deactivated: boolean;
}

const scopedQuery = (whiteLabelId?: string | null) => (whiteLabelId ? `?whiteLabelId=${encodeURIComponent(whiteLabelId)}` : "");

export const getAdminPermissions = () => request<AdminPermissionDefinition[]>("/api/admin/permissions");
export const getWhiteLabelOptions = () => request<WhiteLabelOption[]>("/api/admin/white-label-options");
export type WhiteLabelSelectorOption = Pick<WhiteLabelOption, "id" | "name" | "isPlatform" | "deactivated">;
export const getWhiteLabelSelector = () => request<WhiteLabelSelectorOption[]>("/api/admin/white-label-selector");
export const getAdministrators = (whiteLabelId?: string | null) =>
  request<AdministratorRow[]>(`/api/admin/administrators${scopedQuery(whiteLabelId)}`);
export const createAdministrator = (input: { email: string; displayName: string; password: string; roleId: string; whiteLabelId?: string | null }) =>
  csrfRequest<{ id: string }>("/api/admin/administrators", { method: "POST", body: JSON.stringify(input) });
export const updateAdministrator = (id: string, input: { displayName?: string; roleId?: string; status?: "Active" | "Disabled" }) =>
  csrfRequest<{ id: string }>(`/api/admin/administrators/${encodeURIComponent(id)}`, { method: "PUT", body: JSON.stringify(input) });
export const resetAdministratorPassword = (id: string, password: string) =>
  csrfRequest<{ id: string }>(`/api/admin/administrators/${encodeURIComponent(id)}/password`, { method: "POST", body: JSON.stringify({ password }) });
export const getAdminRoles = (whiteLabelId?: string | null) =>
  request<AdminRoleRow[]>(`/api/admin/roles${scopedQuery(whiteLabelId)}`);
export const createAdminRole = (input: { name: string; permissions: string[]; whiteLabelId?: string | null }) =>
  csrfRequest<{ id: string }>("/api/admin/roles", { method: "POST", body: JSON.stringify(input) });
export const updateAdminRole = (id: string, input: { name: string; permissions: string[] }) =>
  csrfRequest<{ id: string }>(`/api/admin/roles/${encodeURIComponent(id)}`, { method: "PUT", body: JSON.stringify(input) });
export const deleteAdminRole = (id: string) =>
  csrfRequest<void>(`/api/admin/roles/${encodeURIComponent(id)}`, { method: "DELETE" });

// ---------------------------------------------------------------- Trading Settings: catalog visibility

export interface CatalogAccessSwitches { allowedByPlatform: boolean; enabledByTenant: boolean }
export interface CatalogAccessSnapshot {
  whiteLabelId: string; whiteLabelName: string; marketsEnabled: boolean; canManagePlatform: boolean; canManageTenant: boolean;
  categories: Array<CatalogAccessSwitches & { id: string; slug: string; title: string; isActive: boolean }>;
  events: Array<CatalogAccessSwitches & { id: string; categoryId: string; title: string; startsAt: string | null; createdAt: string; openMarkets: number }>;
}
export type CatalogAccessChange = Partial<CatalogAccessSwitches>;

export const getCatalogAccess = (whiteLabelId: string, search?: string) =>
  request<CatalogAccessSnapshot>(`/api/admin/whitelabels/${encodeURIComponent(whiteLabelId)}/catalog-access${search?.trim() ? `?q=${encodeURIComponent(search.trim())}` : ""}`);
export const setCategoryAccess = (whiteLabelId: string, categoryId: string, change: CatalogAccessChange) =>
  csrfRequest<CatalogAccessSwitches>(`/api/admin/whitelabels/${encodeURIComponent(whiteLabelId)}/catalog-access/categories/${encodeURIComponent(categoryId)}`,
    { method: "PUT", body: JSON.stringify(change) });
export const setEventAccess = (whiteLabelId: string, eventId: string, change: CatalogAccessChange) =>
  csrfRequest<CatalogAccessSwitches>(`/api/admin/whitelabels/${encodeURIComponent(whiteLabelId)}/catalog-access/events/${encodeURIComponent(eventId)}`,
    { method: "PUT", body: JSON.stringify(change) });
export const setMarketsEnabled = (whiteLabelId: string, enabled: boolean) =>
  csrfRequest<{ id: string; marketsEnabled: boolean }>(`/api/admin/whitelabels/${encodeURIComponent(whiteLabelId)}/markets-enabled`,
    { method: "PUT", body: JSON.stringify({ enabled }) });

export const proposeGroupReview = (marketId: string, input: { reason: string; actual?: string; sourceUrl?: string; incidentId?: string | null }) =>
  csrfRequest<{ proposalId: string }>(`/api/admin/markets/${encodeURIComponent(marketId)}/group-review`, { method: "POST", body: JSON.stringify(input) });

export const confirmGroupReview = (marketId: string, proposalId: string) =>
  csrfRequest<void>(`/api/admin/markets/${encodeURIComponent(marketId)}/group-review/${encodeURIComponent(proposalId)}/confirm`, { method: "POST", body: "{}" });

export const proposeFootballProtocol = (matchId: string, input: { homeScore: number; awayScore: number; sourceUrl: string; incidentId?: string | null }) =>
  csrfRequest<{ proposalId: string }>(`/api/admin/football-matches/${encodeURIComponent(matchId)}/protocol`, { method: "POST", body: JSON.stringify(input) });

export const confirmFootballProtocol = (matchId: string, proposalId: string) =>
  csrfRequest<void>(`/api/admin/football-matches/${encodeURIComponent(matchId)}/protocol/${encodeURIComponent(proposalId)}/confirm`, { method: "POST", body: "{}" });
