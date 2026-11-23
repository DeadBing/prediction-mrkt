export type ClientUser = {
  id: string; accountId: string; loginAccountId?: string | null; loginAccountBlocked?: boolean | null; whiteLabelId?: string; whiteLabelName?: string;
  displayName: string; email: string; role: "User" | "Admin";
  passwordLoginEnabled: boolean; status: string; country: string | null; phone: string | null;
  isPartner: boolean; partnerSince: string | null; note: string | null; revision: number;
  joinedAt: string; lastVisit: string | null; lastTrade: string | null; verificationStatus: string;
  balanceAtoms: number; reservedAtoms: number; equityAtoms: number; floatingPnlAtoms: number;
  realizedPnlAtoms: number; openPositions: number; openOrders: number; markets: number;
  totalDepositsAtoms: number; totalWithdrawalsAtoms: number; lastDepositAtoms: number | null;
  lastDepositAt: string | null; lastWithdrawalAtoms: number | null; lastWithdrawalAt: string | null;
};
export type OperationRow = { id?: string; user?: ClientUser | null; [key: string]: unknown };
export type OperationPage = { items: OperationRow[]; total: number; page: number; pageSize: number; observedAt: string };
export type ClientMetric = { id: string; value: number | null; unit: "atoms" | "count"; href: string };
export type ClientDashboard = { observedAt: string; paymentsExecutionAvailable: boolean; groups: { id: string; metrics: ClientMetric[] }[] };
export type ClientStatistics = {
  observedAt: string; from: string; to: string; metrics: ClientMetric[];
  methods: { key: string | null; direction: string; amountAtoms: number; count: number }[];
  countries: { key: string | null; direction: string; amountAtoms: number; count: number }[];
  pnlHistoryComplete: boolean; unrecordedPnlMovements: number; paymentsExecutionAvailable: boolean;
};
export type RiskRule = { code: string; threshold: number; enabled: boolean; severity: string; revision: number };
export type ChatDetail = { conversation: { id: string; userId: string; subject: string; status: string; revision: number };
  messages: { id: string; authorId: string; isOperator: boolean; text: string; createdAt: string }[]; next: string | null };
export type SearchValues = Record<string, string | string[] | undefined>;
export type Field = { key: string; label: string; type?: "date" | "select" | "email" | "number"; options?: readonly string[]; required?: boolean };
export type Column = { key: string; label: string; format?: "user" | "date" | "money" | "status" | "country" | "login" };
export type OperationModule = { title: string; group: string; description: string; endpoint: string;
  defaults?: Record<string, string>; filters: Field[]; columns: Column[]; create?: "document" | "payment" | "chat"; notice?: string };
const f = (key: string, label: string, type?: Field["type"], options?: readonly string[]): Field => ({ key, label, type, options });
const c = (key: string, label: string, format?: Column["format"]): Column => ({ key, label, format });
const user = c("user", "Пользователь", "user");
const country = c("user.country", "Страна", "country");
const status = c("status", "Статус", "status");
const fromTo = [f("from", "Дата с", "date"), f("to", "Дата по", "date")];
const userId = f("userId", "ID пользователя");
const countryFilter = f("country", "Код страны");
export const verificationStatuses = ["Unverified", "Pending", "Approved", "Rejected", "Expired", "ResubmissionRequired"] as const;
export const documentTypes = ["Passport", "IdentityCard", "ResidencePermit", "ProofOfAddress"] as const;
export const paymentStatuses = { Deposit: ["Pending", "Processing", "Completed", "Failed", "Rejected", "Cancelled", "Refunded"], Withdrawal: ["Requested", "Pending", "Processing", "Completed", "Rejected", "Cancelled", "Failed"] } as const;
export const riskNames: Record<string, string> = {
  profit_deposit: "Прибыль относительно депозита", profit_amount: "Порог прибыли", floating_loss: "Плавающий убыток",
  withdrawal_ratio: "Вывод относительно депозита", shared_ip: "Общий IP", shared_device: "Общее устройство",
  shared_identity: "Общие контакты", rapid_withdrawal: "Быстрый депозит и вывод", trading_volume: "Необычный торговый объём",
  unusual_pnl: "Необычный P/L", failed_deposits: "Неудачные депозиты", failed_withdrawals: "Неудачные выводы",
};
const chatColumns = [c("startedAt", "Начало", "date"), c("answeredAt", "Первый ответ", "date"), c("lastMessageAt", "Последнее сообщение", "date"), c("finishedAt", "Завершение", "date"), user, c("manager", "Оператор"), status];
const paymentFilters = [userId, f("id", "ID платежа"), ...fromTo, f("method", "Метод"), countryFilter];
const paymentColumns = [c("createdAt", "Дата", "date"), user, country, c("method", "Метод"), c("paymentAccount", "Платёжный счёт"), c("amountAtoms", "Сумма", "money"), status];
export const operationModules: Record<string, OperationModule> = {
  users: { title: "Пользователи", group: "Пользователи", description: "Клиенты, торговая активность и доступ к платформе.", endpoint: "users",
    filters: [f("registeredFrom", "Регистрация с", "date"), f("registeredTo", "Регистрация по", "date"), userId, f("email", "Email", "email"), f("name", "Имя"), f("phone", "Телефон"),
      f("status", "Статус", "select", ["active", "blocked"]), f("verificationStatus", "Верификация", "select", verificationStatuses), countryFilter,
      f("hasDeposit", "Депозит", "select", ["true", "false"]), f("hasWithdrawal", "Есть вывод", "select", ["true", "false"]),
      f("hasOpenPositions", "Есть позиции", "select", ["true", "false"]), f("hasTradingActivity", "Есть сделки", "select", ["true", "false"]), f("partner", "Партнёр", "select", ["true", "false"])],
    columns: [user, c("whiteLabelName", "White Label"), c("joinedAt", "Регистрация", "date"), c("lastVisit", "Последний визит", "date"), c("country", "Страна", "country"), c("verificationStatus", "Верификация", "status"), status,
      c("balanceAtoms", "Баланс", "money"), c("equityAtoms", "Equity", "money"), c("lastTrade", "Последняя сделка", "date")] },
  "users/documents": { title: "Документы", group: "Пользователи", description: "Проверка документов и статуса верификации.", endpoint: "documents", create: "document",
    filters: [userId, f("verificationStatus", "Верификация", "select", verificationStatuses), f("status", "Статус", "select", verificationStatuses.slice(1)), f("type", "Тип документа", "select", documentTypes), f("expired", "Истёк срок", "select", ["true", "false"]), ...fromTo],
    columns: [c("id", "ID документа"), user, c("number", "Номер документа"), c("type", "Тип документа", "status"), c("country", "Страна", "country"), c("uploadedAt", "Загрузка", "date"), c("expiresAt", "Срок действия", "date"), status, c("user.verificationStatus", "Верификация", "status")] },
  "users/support/active": { title: "Активные чаты", group: "Поддержка", description: "Обращения клиентов и ответы операторов.", endpoint: "support", defaults: { history: "false" }, create: "chat", filters: [userId, countryFilter, f("operatorId", "ID оператора")], columns: chatColumns },
  "users/support/history": { title: "История чатов", group: "Поддержка", description: "История обращений и работы операторов.", endpoint: "support", defaults: { history: "true" }, filters: [userId, ...fromTo, countryFilter, f("operatorId", "ID оператора")], columns: chatColumns },
  "users/online": { title: "Пользователи онлайн", group: "Пользователи", description: "Уникальные пользователи с активностью за последние пять минут.", endpoint: "sessions", defaults: { online: "true" }, filters: [countryFilter, userId, ...fromTo],
    columns: [user, c("user.joinedAt", "Регистрация", "date"), c("lastActiveAt", "Последняя активность", "date"), c("ip", "IP"), country, c("device", "Устройство"), c("user.note", "Примечание")] },
  "users/sessions": { title: "Сессии пользователей", group: "Пользователи", description: "Устройства, сроки действия и отзыв доступа.", endpoint: "sessions", filters: [userId, f("type", "Тип", "select", ["Password", "Google"]), f("ip", "IP"), f("userAgent", "User Agent"), ...fromTo],
    columns: [c("lastActiveAt", "Последняя активность", "date"), c("expiresAt", "Истекает", "date"), user, c("ip", "IP"), c("type", "Тип", "status"), c("device", "Устройство"), c("browser", "Браузер"), c("revokedAt", "Отозвана", "date")] },
  "users/logins": { title: "История входов", group: "Пользователи", description: "Успешные и неудачные попытки входа.", endpoint: "logins", filters: [userId, ...fromTo, f("ip", "IP"), countryFilter, f("device", "Устройство"), f("browser", "Браузер"), f("status", "Результат входа", "select", ["Success", "Failed"])],
    columns: [c("createdAt", "Дата и время", "date"), user, c("ip", "IP"), country, c("device", "Устройство"), c("browser", "Браузер"), c("succeeded", "Результат входа", "login")] },
  "users/crosses": { title: "Пересечения аккаунтов", group: "Пользователи", description: "Совпадения по IP, устройству и контактным данным.", endpoint: "crosses", filters: [{ ...userId, required: true }],
    notice: "Совпадение — сигнал для проверки. IP может быть общим; отпечаток браузера не собирается.",
    columns: [user, c("matchType", "Тип совпадения", "status"), c("matchValue", "Совпадение"), c("firstSeen", "Впервые", "date"), c("lastSeen", "Последний раз", "date"), country, c("user.status", "Статус", "status")] },
  "payments/deposits": { title: "Депозиты", group: "Платежи", description: "Реестр заявок на пополнение.", endpoint: "payments", defaults: { direction: "Deposit" }, create: "payment", filters: [...paymentFilters, f("status", "Статус", "select", paymentStatuses.Deposit)], columns: paymentColumns,
    notice: "Провайдер не подключён. Заявки не меняют баланс; исполнение и возвраты недоступны до согласования финансовых правил." },
  "payments/withdrawals": { title: "Выводы", group: "Платежи", description: "Контроль и разбор заявок на вывод.", endpoint: "payments", defaults: { direction: "Withdrawal" }, create: "payment", filters: [...paymentFilters, f("status", "Статус", "select", paymentStatuses.Withdrawal)],
    columns: [...paymentColumns.slice(0, 5), c("transactionReference", "Транзакция"), c("user.accountId", "Счёт"), ...paymentColumns.slice(5)],
    notice: "Провайдер не подключён. Заявки не меняют баланс; исполнение и возвраты недоступны до согласования финансовых правил." },
  risk: { title: "Мониторинг рисков", group: "Риски", description: "Сигналы, история проверки и настраиваемые пороги.", endpoint: "risk", filters: [f("riskType", "Тип риска", "select", Object.keys(riskNames)), userId, ...fromTo, countryFilter, f("severity", "Важность", "select", ["Low", "Medium", "High", "Critical"]), f("status", "Статус", "select", ["Open", "Reviewed", "Dismissed"])],
    notice: "Проверка выполняется каждую минуту. Маржинальная торговля отсутствует, поэтому правило недостаточной маржи не применяется.",
    columns: [user, c("user.accountId", "Счёт"), c("ruleCode", "Тип риска", "status"), c("createdAt", "Дата", "date"), c("user.lastVisit", "Последний визит", "date"), c("user.balanceAtoms", "Баланс", "money"), c("user.equityAtoms", "Equity", "money"), c("user.floatingPnlAtoms", "Плавающий P/L", "money"), c("user.realizedPnlAtoms", "Реализованный P/L", "money"), c("severity", "Важность", "status"), status] },
};

export const statisticViews: Record<string, { title: string; metrics: string[]; filters: Field[] }> = {
  general: { title: "Общая статистика", filters: [...fromTo, countryFilter, f("partner", "Партнёр", "select", ["true", "false"]), f("currency", "Валюта", "select", ["VUSD"])],
    metrics: ["newUsers", "activeUsers", "newPartners", "deposits", "withdrawals", "netCashFlow", "tradingVolume", "numberOfTrades", "openPositions", "totalBalance", "totalEquity"] },
  pnl: { title: "Прибыль и убытки", filters: [...fromTo, countryFilter, userId, f("accountId", "ID счёта"), f("marketId", "ID рынка")],
    metrics: ["grossProfit", "grossLoss", "netPnl", "clientPnl", "companyPnl", "averagePnl", "profitableTrades", "losingTrades", "tradingVolume", "floatingPnl"] },
  payments: { title: "Депозиты и выводы", filters: [...fromTo, countryFilter, userId], metrics: ["deposits", "withdrawals", "netCashFlow", "averageDeposit", "averageWithdrawal", "transactions"] },
  users: { title: "Статистика пользователей", filters: [...fromTo, countryFilter, f("partner", "Партнёр", "select", ["true", "false"])],
    metrics: ["newUsers", "activeUsers", "newPartners", "verifiedUsers", "usersWithDeposit", "usersWithoutDeposit", "usersWithTrading", "usersWithPositions"] },
};
export const metricNames: Record<string, string> = {
  totalUsers: "Всего пользователей", activeUsers: "Активные пользователи", activePartners: "Активные партнёры",
  newUsers: "Новые пользователи", newPartners: "Новые партнёры", deposits: "Депозиты", withdrawals: "Выводы", netCashFlow: "Чистый денежный поток",
  tradingVolume: "Торговый объём", tradingVolumeToday: "Торговый объём сегодня", openPositions: "Открытые позиции", totalEquity: "Общий Equity", floatingPnl: "Плавающий P/L",
  pendingVerifications: "Ожидают верификации", pendingWithdrawals: "Ожидают вывода", activeChats: "Активные чаты", riskAlerts: "Риск-сигналы",
  numberOfTrades: "Количество сделок", totalBalance: "Общий баланс", grossProfit: "Валовая прибыль", grossLoss: "Валовый убыток", netPnl: "Чистый P/L",
  clientPnl: "P/L клиентов", companyPnl: "Комиссионный доход", averagePnl: "Средний P/L", profitableTrades: "Прибыльные продажи", losingTrades: "Убыточные продажи",
  averageDeposit: "Средний депозит", averageWithdrawal: "Средний вывод", transactions: "Количество транзакций", verifiedUsers: "Верифицированные пользователи",
  usersWithDeposit: "С депозитом", usersWithoutDeposit: "Без депозита", usersWithTrading: "Со сделками", usersWithPositions: "С открытыми позициями",
};
export const statusNames: Record<string, string> = {
  active: "Активен", blocked: "Заблокирован", Unverified: "Не верифицирован", Pending: "Ожидает проверки", Approved: "Одобрен", Rejected: "Отклонён", Expired: "Истёк срок", ResubmissionRequired: "Нужна повторная загрузка",
  Passport: "Паспорт", IdentityCard: "Удостоверение личности", ResidencePermit: "Вид на жительство", ProofOfAddress: "Подтверждение адреса",
  Requested: "Запрошен", Processing: "В обработке", Completed: "Выполнен", Failed: "Ошибка", Cancelled: "Отменён", Refunded: "Возвращён",
  Waiting: "Ожидает ответа", Active: "Активен", Closed: "Закрыт", Low: "Низкая", Medium: "Средняя", High: "Высокая", Critical: "Критическая",
  Open: "Открыт", Reviewed: "Проверен", Dismissed: "Отклонён", Password: "Пароль", Success: "Успешно", true: "Да", false: "Нет", Device: "Устройство", Phone: "Телефон",
  ...riskNames,
};

export function queryString(values: SearchValues, defaults: Record<string, string> = {}): string {
  const query = new URLSearchParams(defaults);
  for (const [key, raw] of Object.entries(values)) {
    const value = Array.isArray(raw) ? raw[0] : raw;
    if (value?.trim()) query.set(key, value.trim());
  }
  // Route identity wins over URL edits (a withdrawals page never loads deposits).
  for (const [key, value] of Object.entries(defaults)) query.set(key, value);
  return query.toString();
}
export function formQuery(data: FormData): string {
  const query = new URLSearchParams();
  for (const [key, raw] of data) {
    const value = String(raw).trim(); if (!value) continue;
    if (["from", "to", "registeredFrom", "registeredTo"].includes(key)) {
      const date = new Date(`${value}T00:00:00.000Z`);
      if (!Number.isFinite(date.getTime())) continue;
      if (key === "to" || key === "registeredTo") date.setUTCDate(date.getUTCDate() + 1);
      query.set(key, date.toISOString());
    } else query.set(key, value);
  }
  return query.toString();
}
export function dateInputValue(raw: string | undefined, inclusiveEnd = false): string {
  if (!raw) return "";
  const date = new Date(raw); if (!Number.isFinite(date.getTime())) return "";
  if (inclusiveEnd && raw.includes("T")) date.setUTCDate(date.getUTCDate() - 1);
  return date.toISOString().slice(0, 10);
}
export const countryFlag = (country: string | null | undefined) => /^[A-Z]{2}$/.test(country ?? "")
  ? [...country!].map(c => String.fromCodePoint(127397 + c.charCodeAt(0))).join("") : "";
export function cellValue(row: OperationRow, key: string): unknown {
  return key.split(".").reduce<unknown>((value, part) => value && typeof value === "object" ? (value as Record<string, unknown>)[part] : undefined, row);
}
export function amountAtoms(value: string): number {
  if (!/^\d{1,9}(\.\d{1,4})?$/.test(value.trim())) throw new Error("operations_invalid_amount");
  const [whole, fraction = ""] = value.trim().split(".");
  const atoms = Number(whole) * 10000 + Number(fraction.padEnd(4, "0"));
  if (!Number.isSafeInteger(atoms) || atoms <= 0 || atoms > 1_000_000_000_000) throw new Error("operations_invalid_amount");
  return atoms;
}

export function isOperationReadOnly(endpoint: string, row?: OperationRow): boolean {
  if (!row) return false;
  if (endpoint === "payments") return !["Requested", "Pending"].includes(String(row.status));
  if (endpoint === "documents") return !["Pending", "Approved"].includes(String(row.status));
  return endpoint === "sessions" && !!row.revokedAt;
}

export type ChatHistory = Pick<ChatDetail, "messages" | "next">;
export function refreshChatHistory(current: ChatHistory, incoming: ChatHistory): ChatHistory {
  const anchor = incoming.messages.length ? current.messages.findIndex(message => message.id === incoming.messages[0].id) : -1;
  // Without an overlap, restart from the server cursor so a gap cannot be mistaken for complete history.
  if (anchor < 0) return incoming;
  return { messages: [...current.messages.slice(0, anchor), ...incoming.messages], next: anchor > 0 ? current.next : incoming.next };
}
