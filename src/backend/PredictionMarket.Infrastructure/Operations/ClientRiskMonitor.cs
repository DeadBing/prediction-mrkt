using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Operations;

public static class ClientRiskMonitor
{
    public static async Task<int> EvaluateAsync(PredictionMarketDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        // Serialize the scheduled pass and operator-triggered evaluations. Row creation and refresh remain idempotent.
        await using var transaction = db.Database.IsNpgsql() ? await db.Database.BeginTransactionAsync(ct) : null;
        if (transaction is not null && !await db.Database.SqlQuery<bool>(
                $"""SELECT pg_try_advisory_xact_lock(hashtextextended('prediction-market:client-risk:v1', 0)) AS "Value" """).SingleAsync(ct))
            return 0;
        var rules = await db.ClientRiskRules.AsNoTracking().Where(x => x.Enabled).ToListAsync(ct);
        var clients = ClientReadModels.Users(db, now).Where(x => x.Role == UserRole.User);
        var day = now.AddDays(-1); var month = now.AddDays(-30); var evaluated = 0;
        var recentSessions = db.ClientSessions.Where(x => x.LastActiveAt >= month && x.LastActiveAt <= now);
        Guid? after = null;
        while (rules.Count > 0)
        {
            var page = await clients.Where(x => !after.HasValue || x.Id.CompareTo(after.Value) > 0)
                .OrderBy(x => x.Id).Select(x => x.Id).Take(200).ToArrayAsync(ct);
            if (page.Length == 0) break;

            var users = clients.Where(x => page.Contains(x.Id));
            var alerts = await db.ClientRiskAlerts.Where(x => page.Contains(x.UserId))
                .ToDictionaryAsync(x => (x.UserId, x.RuleCode), ct);
            var newAlertUsers = new HashSet<Guid>();
            foreach (var rule in rules)
            {
                // Shared IP, device and identity rules count distinct people (login accounts), not clients: one person
                // registered on several white labels is not a multi-account signal by itself.
                var threshold = rule.Threshold;
                var candidates = rule.Code switch
                {
                    "profit_deposit" => users.Where(x => x.TotalDepositsAtoms > 0 && (decimal)x.RealizedPnlAtoms * 100 >= (decimal)x.TotalDepositsAtoms * threshold),
                    "profit_amount" => users.Where(x => x.RealizedPnlAtoms >= threshold),
                    "floating_loss" => users.Where(x => x.FloatingPnlAtoms <= -threshold),
                    "unusual_pnl" => users.Where(x => x.RealizedPnlAtoms >= threshold || x.RealizedPnlAtoms <= -threshold),
                    "withdrawal_ratio" => users.Where(x => x.TotalDepositsAtoms > 0 && db.ClientPayments.Any(p => p.UserId == x.Id && p.Direction == PaymentDirection.Withdrawal && p.CreatedAt >= day && p.CreatedAt <= now &&
                        (p.Status == PaymentStatus.Requested || p.Status == PaymentStatus.Pending || p.Status == PaymentStatus.Processing || p.Status == PaymentStatus.Completed) && (decimal)p.AmountAtoms * 100 >= (decimal)x.TotalDepositsAtoms * threshold)),
                    "shared_ip" => users.Where(x => recentSessions.Any(s => s.UserId == x.Id && s.Ip != "unknown" &&
                        recentSessions.Where(o => o.Ip == s.Ip).Join(db.Users, o => o.UserId, o => o.Id, (_, o) => o.AccountId).Distinct().Count() >= threshold)),
                    "shared_device" => users.Where(x => recentSessions.Any(s => s.UserId == x.Id &&
                        recentSessions.Where(o => o.DeviceId == s.DeviceId).Join(db.Users, o => o.UserId, o => o.Id, (_, o) => o.AccountId).Distinct().Count() >= threshold)),
                    "shared_identity" => users.Where(x => db.Users.Where(o => o.NormalizedEmail == x.Email.ToUpper()).Select(o => o.AccountId).Distinct().Count() >= threshold ||
                        (x.Phone != null && db.ClientDetails.Where(o => o.Phone == x.Phone).Join(db.Users, o => o.UserId, o => o.Id, (_, o) => o.AccountId).Distinct().Count() >= threshold)),
                    "rapid_withdrawal" => users.Where(x => db.ClientPayments.Any(p => p.UserId == x.Id && p.Direction == PaymentDirection.Withdrawal && p.CreatedAt >= day && p.CreatedAt <= now &&
                        db.ClientPayments.Any(d => d.UserId == x.Id && d.Direction == PaymentDirection.Deposit && d.Status == PaymentStatus.Completed && d.UpdatedAt <= p.CreatedAt && d.UpdatedAt >= p.CreatedAt.AddMinutes(-threshold)))),
                    "trading_volume" => users.Where(x => db.Fills.Where(f => (f.BuyerAccountId == x.AccountId || f.SellerAccountId == x.AccountId) && f.CreatedAt >= day && f.CreatedAt <= now).Sum(f => (long?)f.GrossAtoms) >= threshold),
                    "failed_deposits" => users.Where(x => db.ClientPayments.Count(p => p.UserId == x.Id && p.Direction == PaymentDirection.Deposit && p.Status == PaymentStatus.Failed && p.UpdatedAt >= day && p.UpdatedAt <= now) >= threshold),
                    "failed_withdrawals" => users.Where(x => db.ClientPayments.Count(p => p.UserId == x.Id && p.Direction == PaymentDirection.Withdrawal && p.Status == PaymentStatus.Failed && p.UpdatedAt >= day && p.UpdatedAt <= now) >= threshold),
                    _ => users.Where(x => false)
                };
                var ids = await candidates.Select(x => x.Id).ToListAsync(ct);
                var evidence = $"rule={rule.Code}; threshold={threshold}";
                foreach (var id in ids)
                {
                    if (alerts.TryGetValue((id, rule.Code), out var alert)) alert.Observe(evidence, rule.Severity, now);
                    else
                    {
                        db.ClientRiskAlerts.Add(ClientRiskAlert.Create(id, rule.Code, evidence, rule.Severity, now));
                        newAlertUsers.Add(id);
                    }
                }
                evaluated += ids.Count;
            }

            if (transaction is not null && newAlertUsers.Count > 0)
            {
                // EF can insert alerts in a different order from their users. Prelock the FK parents in the
                // same order as trading, across every rule and page held by this transaction.
                var ids = newAlertUsers.ToArray();
                await db.Database.SqlQuery<Guid>(
                    $"""SELECT "Id" AS "Value" FROM users WHERE "Id" = ANY({ids}) ORDER BY "Id" FOR KEY SHARE""")
                    .ToArrayAsync(ct);
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            after = page[^1];
        }
        if (transaction is not null) await transaction.CommitAsync(ct);
        return evaluated;
    }
}
