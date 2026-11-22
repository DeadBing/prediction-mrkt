using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Operations;

public sealed class ClientRow
{
    public Guid Id { get; init; }
    public Guid AccountId { get; init; }
    /// <summary>The login account (person) owning this client; equal for one person's clients on several white labels.</summary>
    public Guid? LoginAccountId { get; init; }
    public bool? LoginAccountBlocked { get; init; }
    public Guid WhiteLabelId { get; init; }
    public string WhiteLabelName { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Email { get; init; } = "";
    public UserRole Role { get; init; }
    public bool PasswordLoginEnabled { get; init; }
    public string Status { get; init; } = "";
    public string? Country { get; init; }
    public string? Phone { get; init; }
    public bool IsPartner { get; init; }
    public DateTimeOffset? PartnerSince { get; init; }
    public string? Note { get; init; }
    public long Revision { get; init; }
    public DateTimeOffset JoinedAt { get; init; }
    public DateTimeOffset? LastVisit { get; init; }
    public DateTimeOffset? LastTrade { get; init; }
    public VerificationStatus VerificationStatus { get; init; }
    public long BalanceAtoms { get; init; }
    public long ReservedAtoms { get; init; }
    public long EquityAtoms { get; init; }
    public long FloatingPnlAtoms { get; init; }
    public long RealizedPnlAtoms { get; init; }
    public int OpenPositions { get; init; }
    public int OpenOrders { get; init; }
    public int Markets { get; init; }
    public long TotalDepositsAtoms { get; init; }
    public long TotalWithdrawalsAtoms { get; init; }
    public long? LastDepositAtoms { get; init; }
    public DateTimeOffset? LastDepositAt { get; init; }
    public long? LastWithdrawalAtoms { get; init; }
    public DateTimeOffset? LastWithdrawalAt { get; init; }
}

public sealed class ClientPositionValue
{
    public Guid AccountId { get; init; }
    public Guid MarketId { get; init; }
    public long Quantity { get; init; }
    public long MarkValueAtoms { get; init; }
    public long CostBasisAtoms { get; init; }
    public long RealizedPnlAtoms { get; init; }
}

public static class ClientReadModels
{
    public static IQueryable<ClientPositionValue> Positions(PredictionMarketDbContext db) =>
        from p in db.Positions.AsNoTracking()
        join o in db.Outcomes.AsNoTracking() on p.OutcomeId equals o.Id
        select new ClientPositionValue
        {
            AccountId = p.AccountId, MarketId = o.MarketId, Quantity = p.Quantity,
            CostBasisAtoms = p.CostBasisAtoms, RealizedPnlAtoms = p.RealizedPnlAtoms,
            MarkValueAtoms = p.Quantity * (db.Fills.Where(f => f.OutcomeId == p.OutcomeId)
                .OrderByDescending(f => f.CreatedAt).ThenByDescending(f => f.MatchSequence).ThenByDescending(f => f.ExecutionIndex)
                .Select(f => (int?)f.PriceAtoms).FirstOrDefault() ?? o.InitialProbabilityBps)
        };

    /// <summary>
    /// Client rows, optionally restricted to one white label. Every white-label administrator read goes through the
    /// restricted form, so a client of another white label is never part of the queried set.
    /// </summary>
    public static IQueryable<ClientRow> Users(PredictionMarketDbContext db, DateTimeOffset now, Guid? whiteLabelId)
    {
        var users = db.Users.AsNoTracking();
        if (whiteLabelId is { } scope) users = users.Where(x => x.WhiteLabelId == scope);
        return Users(db, now, users, whiteLabelId is null);
    }

    public static IQueryable<ClientRow> Users(PredictionMarketDbContext db, DateTimeOffset now) => Users(db, now, db.Users.AsNoTracking());

    private static IQueryable<ClientRow> Users(PredictionMarketDbContext db, DateTimeOffset now, IQueryable<PredictionMarket.Domain.Identity.User> source, bool includeAccountId = true)
    {
        var positions = Positions(db);
        return from u in source
               join p in db.UserProfiles.AsNoTracking() on u.Id equals p.UserId
               join w in db.WalletAccounts.AsNoTracking() on u.Id equals w.OwnerUserId
               join d in db.ClientDetails.AsNoTracking() on u.Id equals d.UserId into details
               from d in details.DefaultIfEmpty()
               select new ClientRow
               {
                   Id = u.Id, AccountId = w.Id, LoginAccountId = includeAccountId ? u.AccountId : null,
                   LoginAccountBlocked = includeAccountId ? db.Accounts.Where(a => a.Id == u.AccountId).Select(a => (bool?)a.IsBlocked).FirstOrDefault() : null, WhiteLabelId = u.WhiteLabelId,
                   WhiteLabelName = db.WhiteLabels.Where(l => l.Id == u.WhiteLabelId).Select(l => l.Name).FirstOrDefault() ?? "Premarex",
                   DisplayName = p.DisplayName, Email = u.Email, Role = u.Role,
                   PasswordLoginEnabled = u.PasswordLoginEnabled, Status = u.IsBlocked ? "blocked" : "active",
                   Country = d == null ? null : d.Country, Phone = d == null ? null : d.Phone,
                   IsPartner = d != null && d.IsPartner, PartnerSince = d == null ? null : d.PartnerSince,
                   Note = d == null ? null : d.Note, Revision = d == null ? 0 : d.Revision, JoinedAt = u.CreatedAt,
                   LastVisit = db.ClientSessions.Where(s => s.UserId == u.Id).Select(s => (DateTimeOffset?)s.LastActiveAt).Max(),
                   LastTrade = db.Fills.Where(f => f.BuyerAccountId == w.Id || f.SellerAccountId == w.Id).Select(f => (DateTimeOffset?)f.CreatedAt).Max(),
                   VerificationStatus = db.VerificationDocuments.Any(v => v.UserId == u.Id && v.Status == DocumentStatus.Pending && (v.ExpiresAt == null || v.ExpiresAt > now)) ? VerificationStatus.Pending
                     : db.VerificationDocuments.Any(v => v.UserId == u.Id && v.Status == DocumentStatus.Approved && (v.ExpiresAt == null || v.ExpiresAt > now)) ? VerificationStatus.Approved
                     : db.VerificationDocuments.Where(v => v.UserId == u.Id).OrderByDescending(v => v.UploadedAt).ThenByDescending(v => v.Id)
                         .Select(v => (VerificationStatus?)(v.ExpiresAt != null && v.ExpiresAt <= now ? VerificationStatus.Expired
                             : v.Status == DocumentStatus.Rejected ? VerificationStatus.Rejected : VerificationStatus.ResubmissionRequired)).FirstOrDefault() ?? VerificationStatus.Unverified,
                   BalanceAtoms = w.AvailableAtoms + w.ReservedAtoms, ReservedAtoms = w.ReservedAtoms,
                   EquityAtoms = w.AvailableAtoms + w.ReservedAtoms + (positions.Where(v => v.AccountId == w.Id).Sum(v => (long?)v.MarkValueAtoms) ?? 0),
                   FloatingPnlAtoms = positions.Where(v => v.AccountId == w.Id && v.Quantity > 0).Sum(v => (long?)(v.MarkValueAtoms - v.CostBasisAtoms)) ?? 0,
                   RealizedPnlAtoms = db.Positions.Where(v => v.AccountId == w.Id).Sum(v => (long?)v.RealizedPnlAtoms) ?? 0,
                   OpenPositions = db.Positions.Count(v => v.AccountId == w.Id && v.Quantity > 0),
                   OpenOrders = db.Orders.Count(o => o.AccountId == w.Id && (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled)),
                   Markets = db.Orders.Where(o => o.AccountId == w.Id).Select(o => o.MarketId).Distinct().Count(),
                   TotalDepositsAtoms = db.ClientPayments.Where(v => v.UserId == u.Id && v.Direction == PaymentDirection.Deposit && v.Status == PaymentStatus.Completed).Sum(v => (long?)v.AmountAtoms) ?? 0,
                   TotalWithdrawalsAtoms = db.ClientPayments.Where(v => v.UserId == u.Id && v.Direction == PaymentDirection.Withdrawal && v.Status == PaymentStatus.Completed).Sum(v => (long?)v.AmountAtoms) ?? 0,
                   LastDepositAtoms = db.ClientPayments.Where(v => v.UserId == u.Id && v.Direction == PaymentDirection.Deposit && v.Status == PaymentStatus.Completed).OrderByDescending(v => v.UpdatedAt).ThenByDescending(v => v.Id).Select(v => (long?)v.AmountAtoms).FirstOrDefault(),
                   LastDepositAt = db.ClientPayments.Where(v => v.UserId == u.Id && v.Direction == PaymentDirection.Deposit && v.Status == PaymentStatus.Completed).Select(v => (DateTimeOffset?)v.UpdatedAt).Max(),
                   LastWithdrawalAtoms = db.ClientPayments.Where(v => v.UserId == u.Id && v.Direction == PaymentDirection.Withdrawal && v.Status == PaymentStatus.Completed).OrderByDescending(v => v.UpdatedAt).ThenByDescending(v => v.Id).Select(v => (long?)v.AmountAtoms).FirstOrDefault(),
                   LastWithdrawalAt = db.ClientPayments.Where(v => v.UserId == u.Id && v.Direction == PaymentDirection.Withdrawal && v.Status == PaymentStatus.Completed).Select(v => (DateTimeOffset?)v.UpdatedAt).Max()
               };
    }
}
