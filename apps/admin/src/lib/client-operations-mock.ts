import { userRows } from "./mock-data";
import { metricNames, type ClientMetric, type ClientUser } from "./client-operations";

// Match the dashboard and statistics drill-downs in ClientStatisticsEndpoints.
const metricRoutes: Record<string, string> = {
  activeUsers: "/users?hasTradingActivity=true", activePartners: "/users?partner=true", newPartners: "/users?partner=true",
  deposits: "/payments/deposits", averageDeposit: "/payments/deposits", withdrawals: "/payments/withdrawals",
  averageWithdrawal: "/payments/withdrawals", pendingWithdrawals: "/payments/withdrawals",
  netCashFlow: "/statistics/payments", transactions: "/statistics/payments", tradingVolume: "/statistics/general",
  tradingVolumeToday: "/statistics/general", numberOfTrades: "/statistics/general", companyPnl: "/trading-fees",
  floatingPnl: "/statistics/pnl", netPnl: "/statistics/pnl", averagePnl: "/statistics/pnl", clientPnl: "/statistics/pnl",
  grossProfit: "/statistics/pnl", grossLoss: "/statistics/pnl", profitableTrades: "/statistics/pnl", losingTrades: "/statistics/pnl",
  pendingVerifications: "/users/documents?status=Pending", activeChats: "/users/support/active", riskAlerts: "/risk?status=Open",
  openPositions: "/users?hasOpenPositions=true", usersWithPositions: "/users?hasOpenPositions=true",
  usersWithTrading: "/users?hasTradingActivity=true", verifiedUsers: "/users?verificationStatus=Approved",
  usersWithDeposit: "/users?hasDeposit=true", usersWithoutDeposit: "/users?hasDeposit=false",
};

// New workflows start empty in demo mode. No invented KYC, bank transactions or login evidence.
export function mockClientData(resource: string, rawQuery: string): unknown {
  const query = new URLSearchParams(rawQuery); const now = new Date().toISOString();
  let users: ClientUser[] = userRows.map(u => ({ id: u.id, accountId: `wallet-${u.id}`, loginAccountId: `login-${u.id}`, loginAccountBlocked: false, whiteLabelId: "6f1b8c9e-0000-4000-8000-000000000001", whiteLabelName: "Premarex", displayName: u.displayName,
    email: u.email, role: u.role, passwordLoginEnabled: u.passwordLoginEnabled, status: u.status === "blocked" ? "blocked" : "active",
    country: null, phone: null, isPartner: false, partnerSince: null, note: null, revision: 0, joinedAt: u.joinedAt,
    lastVisit: null, lastTrade: null, verificationStatus: "Unverified", balanceAtoms: u.balanceAtoms + u.reservedAtoms,
    reservedAtoms: u.reservedAtoms, equityAtoms: u.balanceAtoms + u.reservedAtoms, floatingPnlAtoms: 0, realizedPnlAtoms: 0,
    openPositions: 0, openOrders: u.openOrders, markets: u.markets, totalDepositsAtoms: 0, totalWithdrawalsAtoms: 0,
    lastDepositAtoms: null, lastDepositAt: null, lastWithdrawalAtoms: null, lastWithdrawalAt: null }));
  for (const [key, value] of query) {
    if (key === "userId") users = users.filter(u => u.id === value);
    if (key === "email" || key === "name") users = users.filter(u => (key === "email" ? u.email : u.displayName).toLowerCase().includes(value.toLowerCase()));
    if (key === "status" || key === "verificationStatus") users = users.filter(u => u[key] === value);
    if (["country", "phone"].includes(key)) users = [];
    if (["hasDeposit", "hasWithdrawal", "hasOpenPositions", "hasTradingActivity", "partner"].includes(key) && value === "true") users = [];
    if (key === "registeredFrom") users = users.filter(u => u.joinedAt >= value);
    if (key === "registeredTo") users = users.filter(u => u.joinedAt < value);
  }
  users.sort((a, b) => b.joinedAt.localeCompare(a.joinedAt) || a.id.localeCompare(b.id));
  const clients = users.filter(u => u.role === "User");
  const moneyIds = new Set(["deposits", "withdrawals", "netCashFlow", "tradingVolume", "tradingVolumeToday", "totalBalance", "totalEquity", "floatingPnl", "grossProfit", "grossLoss", "netPnl", "clientPnl", "companyPnl", "averagePnl", "averageDeposit", "averageWithdrawal"]);
  const metric = (id: string, value = 0, href = metricRoutes[id] ?? "/users"): ClientMetric => ({
    id, value, unit: moneyIds.has(id) || /^(deposits|withdrawals|netCashFlow)/.test(id) ? "atoms" : "count", href,
  });
  const periods = [
    { suffix: "Today", from: now.slice(0, 10) + "T00:00:00.000Z" },
    ...[7, 30].map(days => ({ suffix: days + "d", from: new Date(Date.parse(now) - days * 86400000).toISOString() })),
  ];
  const total = clients.reduce((sum, u) => sum + u.balanceAtoms, 0);
  if (resource === "dashboard") return { observedAt: now, paymentsExecutionAvailable: false, groups: [
    { id: "users", metrics: [metric("totalUsers", clients.length), metric("activeUsers", 0, "/statistics/users"), metric("activePartners"),
      ...periods.flatMap(({ suffix, from }) => [metric(`newUsers${suffix}`, clients.filter(user => user.joinedAt >= from && user.joinedAt <= now).length, "/users?registeredFrom=" + encodeURIComponent(from)),
        metric(`newPartners${suffix}`, 0, "/statistics/users?from=" + encodeURIComponent(from))])] },
    { id: "finance", metrics: periods.flatMap(({ suffix, from }) => ["deposits", "withdrawals", "netCashFlow"].map(base =>
      metric(base + suffix, 0, metricRoutes[base] + "?from=" + encodeURIComponent(from) + (base === "netCashFlow" ? "" : "&status=Completed")))) },
    { id: "trading", metrics: [metric("tradingVolumeToday"), metric("openPositions"), metric("totalEquity", total, "/statistics/general"), metric("floatingPnl")] },
    { id: "operations", metrics: [metric("pendingVerifications"), metric("pendingWithdrawals"), metric("activeChats"), metric("riskAlerts")] }] };
  if (resource === "statistics") return { observedAt: now, from: query.get("from") ?? new Date(Date.now() - 30 * 86400000).toISOString(), to: query.get("to") ?? now,
    metrics: Object.keys(metricNames).map(id => metric(id, ["totalBalance", "totalEquity"].includes(id) ? total : id === "usersWithoutDeposit" ? clients.length : 0)),
    methods: [], countries: [], pnlHistoryComplete: true, unrecordedPnlMovements: 0, paymentsExecutionAvailable: false };
  if (resource === "support" || resource.startsWith("support/")) {
    const id = "00000000-0000-4000-8000-000000000011";
    const client = userRows.find(row => row.role === "User")!;
    const createdAt = "2026-08-10T12:00:00Z";
    const conversation = { id, userId: client.id, subject: "Demo support", status: "Active", revision: 0,
      startedAt: createdAt, answeredAt: null, lastMessageAt: createdAt, finishedAt: null, manager: null,
      user: users.find(row => row.id === client.id) ?? null };
    if (resource !== "support") return resource === `support/${id}` ? { conversation,
      messages: [{ id: "demo-message", authorId: client.id, isOperator: false, text: "VUSD", createdAt }], next: null } : null;
    const items = query.get("history") !== "true" && conversation.user && !query.get("operatorId") ? [conversation] : [];
    return { items, total: items.length, page: 1, pageSize: 50, observedAt: now };
  }
  if (resource === "risk/rules") return [];
  const page = Math.max(1, Number(query.get("page")) || 1); const pageSize = Math.min(100, Math.max(1, Number(query.get("pageSize")) || 50));
  return { items: resource === "users" ? users.slice((page - 1) * pageSize, page * pageSize) : [], total: resource === "users" ? users.length : 0, page, pageSize, observedAt: now };
}
