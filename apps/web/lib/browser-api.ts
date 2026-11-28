import { safeAssetUrl } from "../../shared/asset-url";
import type { OrderSide, OrderTimeInForce } from "./types";
import { pick, readPrefixedCookie, readStoredLocale, type Locale } from "./locale";
import type { WhiteLabelMode, WhiteLabelPalette } from "./white-label";
import { authReturnPath, brandBasePath, brandIdFromPath, whiteLabelHeader, whiteLabelToken } from "./white-label-path";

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
  isSuperAdmin?: boolean;
  whiteLabelId?: string | null;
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
  expectedFeeProfileId?: string | null;
  expectedFeeProfileRevision?: number;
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
    feeAtoms: number;
    appliedFeeRate: number;
    feeProfileId: string | null;
    feeProfileRevision: number;
  }>;
}

export interface UploadAvatarResponse {
  avatarUrl: string;
}

export interface UploadWhiteLabelMediaResponse {
  mediaUrl: string;
}

export type DisputeStatus = "PendingReview" | "Accepted" | "Rejected" | "Resolved";

export interface AccountDisputeSummary {
  id: string;
  marketId: string;
  resolutionId: string;
  status: DisputeStatus;
  bondStatus?: "Reserved" | "Released" | "Forfeited" | "AwaitingDeposit";
  bondAtoms: number;
  submittedAt: string;
  decision?: { kind: "Accept" | "Reject"; reason: string; createdAt: string } | null;
}

export interface DisputeEligibilityResponse {
  resolutionId: string | null;
  isEligible: boolean;
  ineligibilityReason?: string | null;
  challengeEndsAt: string | null;
  eligibleQuantityAtClose: number;
  exposureAtomsAtClose: number;
  bondAtoms: number;
  availableAtoms: number;
  existingDisputeId?: string | null;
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

function browserLocale(): Locale {
  if (typeof document === "undefined") return "ru";
  return readStoredLocale((name) => readPrefixedCookie(document.cookie, name));
}

function localizedServerDetail(detail: string | undefined, locale: Locale): string | undefined {
  if (!detail) return undefined;
  const translations: Record<string, [string, string]> = {
    "Password must contain at least 10 characters, upper and lower case letters, a number and a symbol.": ["Пароль должен содержать от 10 до 256 символов, заглавную и строчную буквы, цифру и специальный знак.", "Use 10 to 256 characters, including uppercase and lowercase letters, a number and a symbol."],
    "Insufficient available VUSD balance.": ["Недостаточно доступного баланса VUSD.", "Insufficient available VUSD balance."],
    "A blocked user cannot place an order.": ["Заблокированный пользователь не может подать заявку.", "A blocked user cannot place an order."],
    "Market is not open for trading.": ["Рынок не открыт для торговли.", "The market is not open for trading."],
    "Outcome does not belong to the market.": ["Исход не относится к этому рынку.", "The outcome does not belong to this market."],
    "No outcome position is available to sell.": ["Нет доступной позиции по этому исходу для продажи.", "No position in this outcome is available to sell."],
    "Order notional exceeds the pilot limit.": ["Сумма заявки превышает лимит пилота.", "The order value exceeds the pilot limit."],
    "Image exceeds the 5 MiB limit.": ["Изображение превышает лимит 5 МиБ.", "The image exceeds the 5 MiB limit."],
    "Only JPEG, PNG and WebP images are supported.": ["Поддерживаются только изображения JPEG, PNG и WebP.", "Only JPEG, PNG, and WebP images are supported."],
    "Only JPEG, PNG, WebP and GIF images are supported.": ["Поддерживаются только изображения JPEG, PNG, WebP и GIF.", "Only JPEG, PNG, WebP, and GIF images are supported."],
    "Welcome grant treasury is not funded.": ["Регистрация временно недоступна: резерв приветственного начисления не пополнен.", "Registration is temporarily unavailable because the welcome-grant treasury is not funded."],
  };
  const translation = translations[detail];
  return translation ? pick(locale, translation[0], translation[1]) : localizedServerCode(detail, locale);
}

function localizedServerCode(code: string | undefined, locale: Locale): string | undefined {
  const translations: Record<string, [string, string]> = {
    platform_safe_stop: ["Платформа временно приостановила эту операцию.", "This operation is temporarily paused."],
    invalid_asset_url: ["Проверьте адрес изображения.", "Check the image URL."],
    brand_asset_expired: ["Срок хранения загруженного изображения истёк. Загрузите файл ещё раз.", "The uploaded image has expired. Upload the file again."],
    email_already_registered: ["Эта почта уже зарегистрирована.", "This email address is already registered."],
    handle_already_registered: ["Это имя пользователя уже занято.", "This handle is already taken."],
    automatic_binary_market_required: ["Для этого режима нужен бинарный рынок.", "This mode requires a binary market."],
    automatic_classic_quotes_disabled: ["Котирование в этом режиме отключено.", "Quoting is disabled in this mode."],
    automatic_maker_reservation_changed: ["Резерв встречной заявки изменился. Обновите оценку.", "The counterorder reserve changed. Refresh the estimate."],
    automatic_outcome_binding_changed: ["Состав исходов изменился. Обновите рынок.", "The market outcomes changed. Refresh the market."],
    mm_capital_account_mismatch: ["Торговый счёт маркет-мейкера изменился.", "The market maker trading account changed."],
    mm_capital_approval_required: ["Капитал маркет-мейкера ожидает подтверждения.", "Market maker capital awaits approval."],
    mm_capital_pilot_limit_exceeded: ["Достигнут предел капитала маркет-мейкера.", "The market maker capital limit was reached."],
    mm_capital_risk_limit: ["Достигнут предел риска маркет-мейкера.", "The market maker risk limit was reached."],
    empty_file: ["Файл пуст.", "The file is empty."],
    "Client order id is already used by a different order request.": ["Идентификатор заявки уже использован для другой заявки.", "This order ID was already used for a different order."],
    trading_fee_profile_changed: ["Ставки комиссии изменились. Проверьте обновлённые расходы и подтвердите заявку ещё раз.", "Trading fee rates changed. Review the updated costs and confirm the order again."],
    trading_fee_profile_required: ["Обновите страницу, чтобы проверить текущую торговую комиссию.", "Refresh the page to review the current trading fee."],
    automatic_order_limits_invalid: ["Размер заявки или шаг цены не соответствует настройкам рынка. Обновите данные и проверьте значения.", "The order size or price tick does not match this market's settings. Refresh the data and review the values."],
    automatic_p2p_disabled: ["Торговля P2P на этом рынке отключена.", "P2P trading is disabled for this market."],
    automatic_fok_unsupported: ["Этот рынок не поддерживает заявку FOK. Выберите другой срок заявки.", "This market does not support FOK orders. Choose another order duration."],
    resolution_changed: ["Результат уже изменился. Обновите страницу и проверьте новую revision.", "The result has changed. Refresh the page and review the new revision."],
    challenge_window_closed: ["Окно подачи спора уже закрыто.", "The dispute window has closed."],
    positive_position_required: ["Подать спор может только участник с положительной позицией на момент закрытия.", "Only a participant with a positive position at close may submit a dispute."],
    dispute_already_submitted: ["Вы уже подали спор по этому событию.", "You have already submitted a dispute for this event."],
    insufficient_bond_balance: ["Недостаточно доступного VUSD для залога спора.", "Insufficient available VUSD for the dispute bond."],
    user_blocked: ["Заблокированная учётная запись не может подать спор.", "A blocked account cannot submit a dispute."],
    market_not_resolving: ["Сейчас результат этого рынка нельзя оспорить.", "This market result cannot be disputed now."],
    invalid_dispute_reason: ["Укажите содержательное основание спора.", "Provide a meaningful basis for the dispute."],
    whitelabel_slug_taken: ["Такой адрес бренда уже занят. Выберите другой.", "That brand address is already taken. Choose another."],
    whitelabel_draft_limit_reached: ["Вы сохранили максимум черновиков бренда. Удалите или опубликуйте существующие.", "You have saved the maximum number of brand drafts. Remove or publish an existing one."],
    colorscheme_palette_required: ["Не выбрана палитра бренда.", "No brand palette was chosen."],
    colorscheme_duplicate_mode: ["Для одной темы можно сохранить только одну палитру.", "Only one palette can be saved per theme."],
    colorscheme_token_invalid: ["Один из цветов задан неверно. Используйте значение вида #1a2b3c.", "One of the colours is invalid. Use a value such as #1a2b3c."],
    colorscheme_too_many_tokens: ["Слишком много дополнительных цветов.", "Too many additional colours."],
    unknown_colorscheme_mode: ["Неизвестная тема оформления.", "Unknown colour theme."],
    account_exists_join_required: ["У вас уже есть аккаунт с этой почтой. Подтвердите пароль, чтобы открыть счёт на этом сайте.", "You already have an account with this email. Confirm your password to open an account on this site."],
    white_label_join_required: ["У вас ещё нет счёта на этом сайте. Подтвердите вход, чтобы открыть его.", "You do not have an account on this site yet. Confirm to open one."],
    white_label_unavailable: ["Этот сайт сейчас недоступен.", "This site is currently unavailable."],
    market_not_available: ["Этот рынок недоступен для покупки на этом сайте.", "This market is not available for buying on this site."],
    csrf_validation_failed: ["Сессия формы устарела. Обновите страницу и повторите действие.", "The form session has expired. Reload the page and try again."],
  };
  const translation = code ? translations[code] : undefined;
  return translation ? pick(locale, translation[0], translation[1]) : undefined;
}

function currentBrandId(): string | null {
  return typeof window === "undefined" ? null : brandIdFromPath(window.location.pathname);
}

/**
 * Every browser request names the white label of the page it is made from (ADR 0004). The API uses it to register a
 * visitor on that white label and to treat a session of another white label as anonymous here.
 */
export function browserApiFetch(input: string, init: RequestInit = {}): Promise<Response> {
  const headers = new Headers(init.headers);
  headers.set(whiteLabelHeader, whiteLabelToken(currentBrandId()));
  return fetch(input, { ...init, headers });
}

export function browserApiPath(path: string): string {
  return `${browserApiBaseUrl}${path.startsWith("/") ? path : `/${path}`}`;
}

export function googleOAuthStartPath(source: "login" | "register", returnUrl?: string): string {
  const brandId = currentBrandId();
  const query = new URLSearchParams({ returnUrl: authReturnPath(returnUrl, brandBasePath(brandId)), source });
  if (brandId) query.set("whiteLabel", brandId);
  return browserApiPath(`/auth/google/start?${query.toString()}`);
}

async function readError(response: Response): Promise<BrowserApiError> {
  const locale = browserLocale();
  let payload: ErrorPayload | null = null;
  try {
    payload = await response.json() as ErrorPayload;
  } catch {
    // A status-specific message below is more useful than a JSON parse error.
  }
  const code = payload?.error ?? (payload?.detail && /^[a-z][a-z0-9_]+$/.test(payload.detail) ? payload.detail : undefined);
  const message = localizedServerCode(code, locale)
    ?? localizedServerDetail(payload?.detail, locale)
    ?? localizedServerDetail(payload?.title, locale)
    ?? (response.status === 401
      ? pick(locale, "Неверная почта или пароль.", "Incorrect email or password.")
      : pick(locale, "Не удалось выполнить запрос. Попробуйте ещё раз.", "Could not complete the request. Try again."));
  return new BrowserApiError(message, response.status, code);
}

export async function getCsrfToken(): Promise<CsrfResponse> {
  const response = await browserApiFetch(browserApiPath("/auth/csrf"), {
    method: "GET",
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json" },
  });
  if (!response.ok) throw await readError(response);
  return response.json() as Promise<CsrfResponse>;
}

export async function getCurrentUser(): Promise<AuthenticatedUser> {
  const response = await browserApiFetch(browserApiPath("/auth/me"), {
    method: "GET",
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json" },
  });
  if (!response.ok) throw await readError(response);
  return response.json() as Promise<AuthenticatedUser>;
}

async function requestWithCsrf<T>(method: "POST" | "PUT" | "DELETE", path: string, body?: unknown, signal?: AbortSignal, token?: CsrfResponse): Promise<T> {
  const csrf = token ?? await getCsrfToken();
  const headers: Record<string, string> = {
    Accept: "application/json",
    [csrf.header]: csrf.token,
  };
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const response = await browserApiFetch(browserApiPath(path), {
    method, signal,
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

/** Adds a client on the current white label to an existing account; the account password proves ownership. */
export function joinWhiteLabel(input: { email: string; password: string; handle?: string; displayName?: string }): Promise<AuthenticatedUser> {
  return postWithCsrf<AuthenticatedUser>("/auth/join", input);
}

export function changeAccountPassword(currentPassword: string, newPassword: string): Promise<void> {
  return postWithCsrf<void>("/auth/password", { currentPassword, newPassword });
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
  const response = await browserApiFetch(browserApiPath("/account/avatar"), {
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
  if (!payload.avatarUrl) throw new BrowserApiError(pick(browserLocale(), "Сервер не вернул адрес загруженного аватара.", "The server did not return the uploaded avatar URL."), 502);
  return payload;
}

/** Uploads an immutable image version for an editable draft. Treat the returned public media URL as opaque. */
export async function uploadWhiteLabelDraftMedia(
  draftId: string,
  asset: "logo" | "favicon",
  file: File,
): Promise<UploadWhiteLabelMediaResponse> {
  const csrf = await getCsrfToken();
  const form = new FormData();
  form.append("file", file);
  const response = await browserApiFetch(browserApiPath(`/whitelabels/drafts/${encodeURIComponent(draftId)}/media/${asset}`), {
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
  const payload = await response.json() as UploadWhiteLabelMediaResponse;
  const mediaUrl = safeAssetUrl(payload.mediaUrl);
  if (!mediaUrl) throw new BrowserApiError(pick(browserLocale(), "Сервер не вернул адрес изображения бренда.", "The server did not return a brand image URL."), 502);
  return { ...payload, mediaUrl };
}

export interface WhiteLabelDraftPayload {
  name: string;
  defaultLocale: Locale;
  logoUrl?: string | null;
  faviconUrl?: string | null;
  supportEmail?: string | null;
  colorSchemes: Array<{
    mode: WhiteLabelMode;
    name: string;
    palette: WhiteLabelPalette;
    extraTokens?: Record<string, string> | null;
  }>;
}

export interface WhiteLabelDraftResponse {
  id: string;
  slug: string;
  name: string;
  status: "Draft" | "Active" | "Suspended";
  previewPath: string;
}

/**
 * Stores a brand built in the constructor. The whole brand travels in one request, so a save either stores the
 * name and every palette or none of it; the server creates it as a draft with no host.
 */
export function saveWhiteLabelDraft(input: WhiteLabelDraftPayload): Promise<WhiteLabelDraftResponse> {
  return postWithCsrf<WhiteLabelDraftResponse>("/whitelabels/drafts", input);
}

/** Replaces an own draft, so re-saving in the constructor does not leave a trail of near-identical brands. */
export function updateWhiteLabelDraft(id: string, input: WhiteLabelDraftPayload): Promise<WhiteLabelDraftResponse> {
  return requestWithCsrf<WhiteLabelDraftResponse>("PUT", `/whitelabels/drafts/${encodeURIComponent(id)}`, input);
}

export function cancelAccountOrder(orderId: string): Promise<{ orderId: string; status: string }> {
  return requestWithCsrf<{ orderId: string; status: string }>("DELETE", `/orders/${encodeURIComponent(orderId)}`);
}

function orderBody(input: PlaceOrderInput) {
  const limitPriceAtoms = Math.round(input.priceVusd * 10_000);
  if (!Number.isSafeInteger(input.quantity) || input.quantity <= 0) {
    throw new BrowserApiError(pick(browserLocale(), "Количество контрактов должно быть положительным целым числом.", "Contract quantity must be a positive integer."), 400, "invalid_quantity");
  }
  if (!Number.isInteger(limitPriceAtoms) || limitPriceAtoms < 100 || limitPriceAtoms > 9_900) {
    throw new BrowserApiError(pick(browserLocale(), "Цена контракта должна быть от 0,01 до 0,99 VUSD.", "Contract price must be between 0.01 and 0.99 VUSD."), 400, "invalid_price");
  }
  // The ticket and server apply this market's configured notional limit.
  // Classic retains 25 VUSD; Automatic/P2P may explicitly permit a larger order.
  return {
    marketId: input.marketId,
    outcomeId: input.outcomeId,
    side: input.side === "buy" ? "Buy" : "Sell",
    timeInForce: input.timeInForce === "GTC" ? "GoodTillCancelled" : input.timeInForce === "FOK" ? "FillOrKill" : "ImmediateOrCancel",
    limitPriceAtoms,
    quantity: input.quantity,
    clientOrderId: input.clientOrderId ?? crypto.randomUUID(),
    expectedFeeProfileId: input.expectedFeeProfileId,
    expectedFeeProfileRevision: input.expectedFeeProfileRevision,
  };
}

export interface AccountPositionCost {
  outcomeId: string;
  quantity: number;
  costBasisAtoms: number;
}

export async function getAccountPositionCosts(signal?: AbortSignal): Promise<AccountPositionCost[]> {
  const response = await browserApiFetch(browserApiPath("/account/portfolio"), {
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json" },
    signal,
  });
  if (!response.ok) throw await readError(response);
  return response.json() as Promise<AccountPositionCost[]>;
}

export async function getDisputeEligibility(marketId: string): Promise<DisputeEligibilityResponse> {
  const response = await browserApiFetch(browserApiPath(`/markets/${encodeURIComponent(marketId)}/dispute-eligibility`), {
    method: "GET",
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json" },
  });
  if (!response.ok) throw await readError(response);
  return response.json() as Promise<DisputeEligibilityResponse>;
}

export async function getAccountDisputes(): Promise<AccountDisputeSummary[]> {
  const response = await browserApiFetch(browserApiPath("/account/disputes?take=100"), {
    method: "GET",
    credentials: "include",
    cache: "no-store",
    headers: { Accept: "application/json" },
  });
  if (!response.ok) throw await readError(response);
  return response.json() as Promise<AccountDisputeSummary[]>;
}

export function submitMarketDispute(
  marketId: string,
  input: { resolutionId: string; clientRequestId: string; reason: string },
): Promise<AccountDisputeSummary> {
  return postWithCsrf<AccountDisputeSummary>(`/markets/${encodeURIComponent(marketId)}/disputes`, input);
}


export interface OrderExecutionEstimate { filledQuantity: number; grossAtoms: number; feeAtoms: number }

export function previewOrder(input: PlaceOrderInput, signal: AbortSignal) {
  return requestWithCsrf<OrderExecutionEstimate>("POST", "/orders/preview", orderBody(input), signal);
}

export function placeOrder(input: PlaceOrderInput, csrf: CsrfResponse) {
  return requestWithCsrf<PlaceOrderResponse>("POST", "/orders", orderBody(input), undefined, csrf);
}
