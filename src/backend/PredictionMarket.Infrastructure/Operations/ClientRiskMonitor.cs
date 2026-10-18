using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Operations;

public static class ClientRiskMonitor
{
    public static async Task<int> EvaluateAsync(PredictionMarketDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var rules = await db.ClientRiskRules.AsNoTracking().Where(x => x.Enabled).ToListAsync(ct);
        var users = ClientReadModels.Users(db, now).Where(x => x.Role == UserRole.User);
        var day = now.AddDays(-1); var month = now.AddDays(-30); var evaluated = 0;
        var recentSessions = db.ClientSessions.Where(x => x.LastActiveAt >= month && x.LastActiveAt <= now);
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
            Guid? after = null;
            while (true)
            {
                var ids = await candidates.Where(x => !after.HasValue || x.Id.CompareTo(after.Value) > 0)
                    .OrderBy(x => x.Id).Select(x => x.Id).Take(200).ToListAsync(ct);
                if (ids.Count == 0) break;
                var alerts = await db.ClientRiskAlerts.Where(x => x.RuleCode == rule.Code && ids.Contains(x.UserId)).ToDictionaryAsync(x => x.UserId, ct);
                var evidence = $"rule={rule.Code}; threshold={threshold}";
                foreach (var id in ids)
                {
                    if (alerts.TryGetValue(id, out var alert)) alert.Observe(evidence, rule.Severity, now);
                    else db.ClientRiskAlerts.Add(ClientRiskAlert.Create(id, rule.Code, evidence, rule.Severity, now));
                }
                await db.SaveChangesAsync(ct);
                // Bound tracking memory across large user populations; callers use a dedicated scope.
                db.ChangeTracker.Clear(); evaluated += ids.Count; after = ids[^1];
            }
        }
        return evaluated;
    }
}
