using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Infrastructure.Operations;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public static partial class ClientOperationsEndpoints
{
    private sealed record ClientMetric(string Id, decimal? Value, string Unit, string Href);
    private static ClientMetric Count(string id, decimal value, string href) => new(id, value, "count", href);
    private static ClientMetric Money(string id, decimal? value, string href) => new(id, value, "atoms", href);

    private static async Task<IResult> DashboardAsync(Guid? whiteLabelId, System.Security.Claims.ClaimsPrincipal principal,
        PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var scoped = ClientReadModels.Users(db, now, Scope(principal, whiteLabelId));
        var users = scoped.Where(x => x.Role == UserRole.User);
        var activeSince = now.AddDays(-30);
        var userMetrics = new List<ClientMetric>
        {
            Count("totalUsers", await users.CountAsync(ct), "/users"),
            Count("activeUsers", await users.CountAsync(x => x.LastTrade >= activeSince && x.LastTrade <= now, ct), "/statistics/users"),
            Count("activePartners", await users.CountAsync(x => x.IsPartner && x.Status == "active", ct), "/users?partner=true")
        };
        var finance = new List<ClientMetric>();
        foreach (var (suffix, start) in new[] { ("Today", today), ("7d", now.AddDays(-7)), ("30d", now.AddDays(-30)) })
        {
            var from = Uri.EscapeDataString(start.ToString("O"));
            userMetrics.Add(Count($"newUsers{suffix}", await users.CountAsync(x => x.JoinedAt >= start && x.JoinedAt <= now, ct), $"/users?registeredFrom={from}"));
            userMetrics.Add(Count($"newPartners{suffix}", await users.CountAsync(x => x.IsPartner && x.PartnerSince >= start && x.PartnerSince <= now, ct), $"/statistics/users?from={from}"));
            var payments = db.ClientPayments.Where(x => x.Status == PaymentStatus.Completed && x.UpdatedAt >= start && x.UpdatedAt <= now && users.Any(u => u.Id == x.UserId));
            var deposits = await payments.Where(x => x.Direction == PaymentDirection.Deposit).SumAsync(x => (long?)x.AmountAtoms, ct) ?? 0;
            var withdrawals = await payments.Where(x => x.Direction == PaymentDirection.Withdrawal).SumAsync(x => (long?)x.AmountAtoms, ct) ?? 0;
            finance.Add(Money($"deposits{suffix}", deposits, $"/payments/deposits?from={from}&status=Completed"));
            finance.Add(Money($"withdrawals{suffix}", withdrawals, $"/payments/withdrawals?from={from}&status=Completed"));
            finance.Add(Money($"netCashFlow{suffix}", deposits - withdrawals, $"/statistics/payments?from={from}"));
        }
        var accounts = users.Select(x => x.AccountId);
        var volume = await db.Fills.Where(x => x.CreatedAt >= today && x.CreatedAt <= now && (accounts.Contains(x.BuyerAccountId) || (x.SellerAccountId.HasValue && accounts.Contains(x.SellerAccountId.Value))))
            .SumAsync(x => (long?)x.GrossAtoms, ct) ?? 0;
        return Results.Ok(new
        {
            observedAt = now, paymentsExecutionAvailable = false,
            groups = new[]
            {
                new { id = "users", metrics = userMetrics.ToArray() }, new { id = "finance", metrics = finance.ToArray() },
                new { id = "trading", metrics = new[] {
                    Money("tradingVolumeToday", volume, "/statistics/general"),
                    Count("openPositions", await users.SumAsync(x => x.OpenPositions, ct), "/users?hasOpenPositions=true"),
                    Money("totalEquity", await users.SumAsync(x => (long?)x.EquityAtoms, ct) ?? 0, "/statistics/general"),
                    Money("floatingPnl", await users.SumAsync(x => (long?)x.FloatingPnlAtoms, ct) ?? 0, "/statistics/pnl") } },
                new { id = "operations", metrics = new[] {
                    Count("pendingVerifications", await users.CountAsync(x => x.VerificationStatus == VerificationStatus.Pending, ct), "/users/documents?status=Pending"),
                    Count("pendingWithdrawals", await db.ClientPayments.CountAsync(x => x.Direction == PaymentDirection.Withdrawal && (x.Status == PaymentStatus.Requested || x.Status == PaymentStatus.Pending || x.Status == PaymentStatus.Processing) && scoped.Any(u => u.Id == x.UserId), ct), "/payments/withdrawals"),
                    Count("activeChats", await db.SupportConversations.CountAsync(x => x.Status != SupportStatus.Closed && scoped.Any(u => u.Id == x.UserId), ct), "/users/support/active"),
                    Count("riskAlerts", await db.ClientRiskAlerts.CountAsync(x => x.Status == RiskStatus.Open && scoped.Any(u => u.Id == x.UserId), ct), "/risk?status=Open") } }
            }
        });
    }

    private static async Task<IResult> StatisticsAsync([AsParameters] ClientQuery f, System.Security.Claims.ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        f.Validate(); var now = clock.GetUtcNow(); var start = f.From?.ToUniversalTime() ?? now.AddDays(-30); var to = f.To?.ToUniversalTime() ?? now;
        if (start >= to || to - start > TimeSpan.FromDays(3660)) throw new DomainException("operations_invalid_filter");
        var users = FilterUsers(ClientReadModels.Users(db, now, Scope(principal, f.WhiteLabelId)), f).Where(x => x.Role == UserRole.User);
        var accounts = users.Select(x => x.AccountId);
        var fills = db.Fills.AsNoTracking().Where(x => x.CreatedAt >= start && x.CreatedAt < to &&
            (accounts.Contains(x.BuyerAccountId) || (x.SellerAccountId.HasValue && accounts.Contains(x.SellerAccountId.Value))));
        var positions = ClientReadModels.Positions(db).Where(x => accounts.Contains(x.AccountId));
        var movements = from m in db.PositionMovements.AsNoTracking()
            join o in db.Outcomes.AsNoTracking() on m.OutcomeId equals o.Id
            where m.FromAccountId != null && accounts.Contains(m.FromAccountId.Value) && m.CreatedAt >= start && m.CreatedAt < to
            select new { m.RealizedPnlAtoms, m.Type, o.MarketId };
        if (f.MarketId.HasValue)
        {
            fills = fills.Where(x => x.MarketId == f.MarketId.Value);
            positions = positions.Where(x => x.MarketId == f.MarketId.Value);
            movements = movements.Where(x => x.MarketId == f.MarketId.Value);
        }
        var activeAccounts = fills.Select(x => x.BuyerAccountId).Concat(fills.Where(x => x.SellerAccountId != null).Select(x => x.SellerAccountId!.Value)).Distinct();
        var payments = from p in db.ClientPayments.AsNoTracking() join u in users on p.UserId equals u.Id
            where p.Status == PaymentStatus.Completed && p.UpdatedAt >= start && p.UpdatedAt < to
            select new { p.Direction, p.AmountAtoms, p.Method, u.Country };
        var deposits = await payments.Where(x => x.Direction == PaymentDirection.Deposit).SumAsync(x => (long?)x.AmountAtoms, ct) ?? 0;
        var withdrawals = await payments.Where(x => x.Direction == PaymentDirection.Withdrawal).SumAsync(x => (long?)x.AmountAtoms, ct) ?? 0;
        var depositCount = await payments.CountAsync(x => x.Direction == PaymentDirection.Deposit, ct);
        var withdrawalCount = await payments.CountAsync(x => x.Direction == PaymentDirection.Withdrawal, ct);
        var unknownPnl = await movements.CountAsync(x => x.RealizedPnlAtoms == null, ct);
        var grossProfit = await movements.Where(x => x.RealizedPnlAtoms > 0).SumAsync(x => x.RealizedPnlAtoms, ct) ?? 0;
        var grossLoss = await movements.Where(x => x.RealizedPnlAtoms < 0).SumAsync(x => x.RealizedPnlAtoms, ct) ?? 0;
        var pnlCount = await movements.CountAsync(x => x.RealizedPnlAtoms.HasValue, ct);
        var net = grossProfit + grossLoss;
        var metrics = new[]
        {
            Count("newUsers", await users.CountAsync(x => x.JoinedAt >= start && x.JoinedAt < to, ct), "/users"),
            Count("activeUsers", await users.CountAsync(x => activeAccounts.Contains(x.AccountId), ct), "/users?hasTradingActivity=true"),
            Count("newPartners", await users.CountAsync(x => x.IsPartner && x.PartnerSince >= start && x.PartnerSince < to, ct), "/users?partner=true"),
            Money("deposits", deposits, "/payments/deposits"), Money("withdrawals", withdrawals, "/payments/withdrawals"),
            Money("netCashFlow", deposits - withdrawals, "/statistics/payments"),
            Money("tradingVolume", await fills.SumAsync(x => (long?)x.GrossAtoms, ct) ?? 0, "/statistics/general"),
            Count("numberOfTrades", await fills.Select(x => x.ExecutionGroupId).Distinct().CountAsync(ct), "/statistics/general"),
            Count("openPositions", await positions.CountAsync(x => x.Quantity > 0, ct), "/users?hasOpenPositions=true"),
            Money("totalBalance", await users.SumAsync(x => (long?)x.BalanceAtoms, ct) ?? 0, "/users"),
            Money("totalEquity", await users.SumAsync(x => (long?)x.BalanceAtoms, ct) + (await positions.SumAsync(x => (long?)x.MarkValueAtoms, ct) ?? 0) ?? 0, "/users"),
            Money("floatingPnl", await positions.Where(x => x.Quantity > 0).SumAsync(x => (long?)(x.MarkValueAtoms - x.CostBasisAtoms)), "/statistics/pnl"),
            Money("grossProfit", unknownPnl == 0 ? grossProfit : null, "/statistics/pnl"),
            Money("grossLoss", unknownPnl == 0 ? grossLoss : null, "/statistics/pnl"),
            Money("netPnl", unknownPnl == 0 ? net : null, "/statistics/pnl"),
            Money("clientPnl", unknownPnl == 0 ? net : null, "/statistics/pnl"),
            Money("companyPnl", await fills.SumAsync(x => (long?)((accounts.Contains(x.BuyerAccountId) ? x.BuyerFeeAtoms : 0)
                + (x.SellerAccountId.HasValue && accounts.Contains(x.SellerAccountId.Value) ? x.SellerFeeAtoms : 0)), ct) ?? 0, "/trading-fees"),
            Money("averagePnl", unknownPnl == 0 && pnlCount > 0 ? (decimal)net / pnlCount : null, "/statistics/pnl"),
            new ClientMetric("profitableTrades", unknownPnl == 0 ? await movements.CountAsync(x => x.Type == PositionMovementType.Trade && x.RealizedPnlAtoms > 0, ct) : null, "count", "/statistics/pnl"),
            new ClientMetric("losingTrades", unknownPnl == 0 ? await movements.CountAsync(x => x.Type == PositionMovementType.Trade && x.RealizedPnlAtoms < 0, ct) : null, "count", "/statistics/pnl"),
            Money("averageDeposit", depositCount == 0 ? null : (decimal)deposits / depositCount, "/payments/deposits"),
            Money("averageWithdrawal", withdrawalCount == 0 ? null : (decimal)withdrawals / withdrawalCount, "/payments/withdrawals"),
            Count("transactions", depositCount + withdrawalCount, "/statistics/payments"),
            Count("verifiedUsers", await users.CountAsync(x => x.VerificationStatus == VerificationStatus.Approved, ct), "/users?verificationStatus=Approved"),
            Count("usersWithDeposit", await users.CountAsync(x => x.TotalDepositsAtoms > 0, ct), "/users?hasDeposit=true"),
            Count("usersWithoutDeposit", await users.CountAsync(x => x.TotalDepositsAtoms == 0, ct), "/users?hasDeposit=false"),
            Count("usersWithTrading", await users.CountAsync(x => x.LastTrade != null, ct), "/users?hasTradingActivity=true"),
            Count("usersWithPositions", await users.CountAsync(x => x.OpenPositions > 0, ct), "/users?hasOpenPositions=true")
        };
        var methods = await payments.GroupBy(x => new { x.Method, x.Direction }).Select(g => new { key = g.Key.Method, g.Key.Direction, amountAtoms = g.Sum(x => x.AmountAtoms), count = g.Count() }).OrderBy(x => x.key).Take(100).ToListAsync(ct);
        var countries = await payments.GroupBy(x => new { x.Country, x.Direction }).Select(g => new { key = g.Key.Country, g.Key.Direction, amountAtoms = g.Sum(x => x.AmountAtoms), count = g.Count() }).OrderBy(x => x.key).Take(500).ToListAsync(ct);
        return Results.Ok(new { observedAt = now, from = start, to, metrics, methods, countries, pnlHistoryComplete = unknownPnl == 0, unrecordedPnlMovements = unknownPnl, paymentsExecutionAvailable = false });
    }
}
