using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Infrastructure.Operations;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public sealed class ClientQuery
{
    public Guid? UserId { get; init; }
    public Guid? Id { get; init; }
    public Guid? AccountId { get; init; }
    public Guid? MarketId { get; init; }
    public Guid? OperatorId { get; init; }
    /// <summary>A platform administrator's white-label filter; ignored for a white-label administrator.</summary>
    public Guid? WhiteLabelId { get; init; }
    public string? Q { get; init; }
    public string? Email { get; init; }
    public string? Name { get; init; }
    public string? Phone { get; init; }
    public string? Status { get; init; }
    public string? VerificationStatus { get; init; }
    public string? Country { get; init; }
    public string? Type { get; init; }
    public string? Direction { get; init; }
    public string? Method { get; init; }
    public string? Ip { get; init; }
    public string? UserAgent { get; init; }
    public string? Device { get; init; }
    public string? Browser { get; init; }
    public string? RiskType { get; init; }
    public string? Severity { get; init; }
    public string? Currency { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    public DateTimeOffset? RegisteredFrom { get; init; }
    public DateTimeOffset? RegisteredTo { get; init; }
    public bool? HasDeposit { get; init; }
    public bool? HasWithdrawal { get; init; }
    public bool? HasOpenPositions { get; init; }
    public bool? HasTradingActivity { get; init; }
    public bool? Partner { get; init; }
    public bool? Expired { get; init; }
    public bool? Online { get; init; }
    public bool? History { get; init; }
    public int? Page { get; init; }
    public int? PageSize { get; init; }
    public int Number => Page ?? 1;
    public int Size => PageSize ?? 50;
    public void Validate()
    {
        if (Number is < 1 or > 100_000 || Size is < 1 or > 100 || From > To || RegisteredFrom > RegisteredTo
            || new[] { Q, Email, Name, Phone, Status, VerificationStatus, Country, Type, Direction, Method, Ip, UserAgent, Device, Browser, RiskType, Severity, Currency }.Any(x => x?.Length > 512))
            throw new DomainException("operations_invalid_filter");
        if (Country is not null) OperationsInput.Country(Country);
        if (Currency is not (null or "" or "VUSD")) throw new DomainException("operations_invalid_currency");
    }
}

public static partial class ClientOperationsEndpoints
{
    private static IQueryable<ClientRow> FilterUsers(IQueryable<ClientRow> query, ClientQuery f)
    {
        f.Validate();
        if (f.UserId is { } id) query = query.Where(x => x.Id == id);
        if (f.AccountId is { } account) query = query.Where(x => x.AccountId == account);
        if (!string.IsNullOrWhiteSpace(f.Q)) { var q = f.Q.Trim().ToLowerInvariant(); query = query.Where(x => x.Email.ToLower().Contains(q) || x.DisplayName.ToLower().Contains(q)); }
        if (!string.IsNullOrWhiteSpace(f.Email)) { var email = f.Email.Trim().ToLowerInvariant(); query = query.Where(x => x.Email.ToLower().Contains(email)); }
        if (!string.IsNullOrWhiteSpace(f.Name)) { var name = f.Name.Trim().ToLowerInvariant(); query = query.Where(x => x.DisplayName.ToLower().Contains(name)); }
        if (!string.IsNullOrWhiteSpace(f.Phone)) query = query.Where(x => x.Phone == f.Phone);
        if (!string.IsNullOrWhiteSpace(f.Country)) { var country = OperationsInput.Country(f.Country); query = query.Where(x => x.Country == country); }
        if (f.Partner.HasValue) query = query.Where(x => x.IsPartner == f.Partner.Value);
        if (f.RegisteredFrom.HasValue) query = query.Where(x => x.JoinedAt >= f.RegisteredFrom.Value);
        if (f.RegisteredTo.HasValue) query = query.Where(x => x.JoinedAt < f.RegisteredTo.Value);
        if (!string.IsNullOrWhiteSpace(f.VerificationStatus)) { var status = Parse<VerificationStatus>(f.VerificationStatus); query = query.Where(x => x.VerificationStatus == status); }
        if (f.HasDeposit.HasValue) query = query.Where(x => (x.TotalDepositsAtoms > 0) == f.HasDeposit.Value);
        if (f.HasWithdrawal.HasValue) query = query.Where(x => (x.TotalWithdrawalsAtoms > 0) == f.HasWithdrawal.Value);
        if (f.HasOpenPositions.HasValue) query = query.Where(x => (x.OpenPositions > 0) == f.HasOpenPositions.Value);
        if (f.HasTradingActivity.HasValue) query = query.Where(x => (x.LastTrade != null) == f.HasTradingActivity.Value);
        return query;
    }
    private static async Task<IResult> PageAsync<T>(IQueryable<T> query, ClientQuery f, DateTimeOffset now, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        return Results.Ok(new { items = await query.Skip((f.Number - 1) * f.Size).Take(f.Size).ToListAsync(ct), total, page = f.Number, pageSize = f.Size, observedAt = now });
    }
    private static Task<IResult> UsersAsync([AsParameters] ClientQuery f, System.Security.Claims.ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var query = FilterUsers(ClientReadModels.Users(db, clock.GetUtcNow(), Scope(principal, f.WhiteLabelId)), f);
        if (!string.IsNullOrEmpty(f.Status))
        {
            if (f.Status is not ("active" or "blocked")) throw new DomainException("operations_invalid_filter");
            query = query.Where(x => x.Status == f.Status);
        }
        return PageAsync(query.OrderByDescending(x => x.JoinedAt).ThenBy(x => x.Id), f, clock.GetUtcNow(), ct);
    }
    private static Task<IResult> DocumentsAsync([AsParameters] ClientQuery f, System.Security.Claims.ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var users = FilterUsers(ClientReadModels.Users(db, now, Scope(principal, f.WhiteLabelId)), f);
        var query = from d in db.VerificationDocuments.AsNoTracking() join u in users on d.UserId equals u.Id
            select new { d.Id, User = u, d.Number, d.Type, d.Country, d.UploadedAt, d.ExpiresAt, d.ReviewReason, d.Revision,
                Status = d.ExpiresAt <= now ? DocumentStatus.Expired : d.Status };
        if (!string.IsNullOrEmpty(f.Status)) { var status = Parse<DocumentStatus>(f.Status); query = query.Where(x => x.Status == status); }
        if (!string.IsNullOrEmpty(f.Type)) { var type = Parse<DocumentType>(f.Type); query = query.Where(x => x.Type == type); }
        if (f.Expired.HasValue) query = query.Where(x => (x.ExpiresAt != null && x.ExpiresAt <= now) == f.Expired.Value);
        if (f.From.HasValue) query = query.Where(x => x.UploadedAt >= f.From.Value);
        if (f.To.HasValue) query = query.Where(x => x.UploadedAt < f.To.Value);
        return PageAsync(query.OrderByDescending(x => x.UploadedAt).ThenBy(x => x.Id), f, now, ct);
    }
    private static Task<IResult> PaymentsAsync([AsParameters] ClientQuery f, System.Security.Claims.ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var users = FilterUsers(ClientReadModels.Users(db, now, Scope(principal, f.WhiteLabelId)), f);
        var query = from p in db.ClientPayments.AsNoTracking() join u in users on p.UserId equals u.Id
            select new { p.Id, User = u, p.Direction, p.Status, p.Method, p.PaymentAccount, p.TransactionReference,
                p.AmountAtoms, p.Currency, p.CreatedAt, p.UpdatedAt, p.Reason, p.Revision };
        if (f.Id.HasValue) query = query.Where(x => x.Id == f.Id.Value);
        if (!string.IsNullOrEmpty(f.Direction)) { var direction = Parse<PaymentDirection>(f.Direction); query = query.Where(x => x.Direction == direction); }
        if (!string.IsNullOrEmpty(f.Status)) { var status = Parse<PaymentStatus>(f.Status); query = query.Where(x => x.Status == status); }
        if (!string.IsNullOrEmpty(f.Method)) query = query.Where(x => x.Method == f.Method);
        if (f.From.HasValue) query = query.Where(x => x.CreatedAt >= f.From.Value);
        if (f.To.HasValue) query = query.Where(x => x.CreatedAt < f.To.Value);
        return PageAsync(query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id), f, now, ct);
    }
    private static Task<IResult> ConversationsAsync([AsParameters] ClientQuery f, System.Security.Claims.ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var users = FilterUsers(ClientReadModels.Users(db, now, Scope(principal, f.WhiteLabelId)), f);
        var query = from c in db.SupportConversations.AsNoTracking() join u in users on c.UserId equals u.Id
            select new { c.Id, User = u, c.Subject, c.ManagerId, Manager = db.AdminAccounts.Where(a => a.Id == c.ManagerId).Select(a => a.DisplayName).FirstOrDefault()
                ?? db.UserProfiles.Where(p => p.UserId == c.ManagerId).Select(p => p.DisplayName).FirstOrDefault(),
                c.Status, c.StartedAt, c.AnsweredAt, c.LastMessageAt, c.FinishedAt, c.Revision };
        if (f.History == false) query = query.Where(x => x.Status != SupportStatus.Closed);
        if (f.OperatorId.HasValue) query = query.Where(x => x.ManagerId == f.OperatorId.Value);
        if (!string.IsNullOrEmpty(f.Status)) { var status = Parse<SupportStatus>(f.Status); query = query.Where(x => x.Status == status); }
        if (f.From.HasValue) query = query.Where(x => x.StartedAt >= f.From.Value);
        if (f.To.HasValue) query = query.Where(x => x.StartedAt < f.To.Value);
        return PageAsync(query.OrderByDescending(x => x.LastMessageAt).ThenBy(x => x.Id), f, now, ct);
    }
    private static Task<IResult> SessionsAsync([AsParameters] ClientQuery f, System.Security.Claims.ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var users = FilterUsers(ClientReadModels.Users(db, now, Scope(principal, f.WhiteLabelId)), f);
        var sessions = db.ClientSessions.AsNoTracking();
        if (f.Online == true)
        {
            var boundary = now.AddMinutes(-5);
            sessions = sessions.Where(x => x.LastActiveAt > boundary && x.LastActiveAt <= now && x.ExpiresAt > now && x.RevokedAt == null);
            var active = sessions;
            sessions = sessions.Where(x => !active.Any(y => y.UserId == x.UserId && (y.LastActiveAt > x.LastActiveAt || (y.LastActiveAt == x.LastActiveAt && y.Id.CompareTo(x.Id) > 0))));
            users = users.Where(x => x.Status != "blocked");
        }
        if (!string.IsNullOrEmpty(f.Ip)) sessions = sessions.Where(x => x.Ip == f.Ip);
        if (!string.IsNullOrEmpty(f.Type)) sessions = sessions.Where(x => x.Type == f.Type);
        if (!string.IsNullOrEmpty(f.UserAgent)) sessions = sessions.Where(x => x.UserAgent.Contains(f.UserAgent));
        if (f.From.HasValue) sessions = sessions.Where(x => x.LastActiveAt >= f.From.Value);
        if (f.To.HasValue) sessions = sessions.Where(x => x.LastActiveAt < f.To.Value);
        var query = from s in sessions join u in users on s.UserId equals u.Id
            select new { s.Id, User = u, s.Ip, s.Type, s.Device, s.Browser, s.UserAgent, s.LastActiveAt, s.ExpiresAt, s.RevokedAt };
        return PageAsync(query.OrderByDescending(x => x.LastActiveAt).ThenBy(x => x.Id), f, now, ct);
    }
    private static Task<IResult> LoginsAsync([AsParameters] ClientQuery f, System.Security.Claims.ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); f.Validate();
        var query = from l in db.ClientLogins.AsNoTracking()
            join u in ClientReadModels.Users(db, now, Scope(principal, f.WhiteLabelId)) on l.UserId equals u.Id into users
            from u in users.DefaultIfEmpty()
            select new { l.Id, User = u, l.UserId, l.Ip, l.Device, l.Browser, l.Succeeded, l.CreatedAt };
        if (f.UserId.HasValue) query = query.Where(x => x.UserId == f.UserId.Value);
        // An attempt that matched no client cannot be attributed to a white label, so only the platform sees it.
        if (Scope(principal, f.WhiteLabelId) is not null) query = query.Where(x => x.User != null);
        if (!string.IsNullOrEmpty(f.Country)) { var country = OperationsInput.Country(f.Country); query = query.Where(x => x.User != null && x.User.Country == country); }
        if (!string.IsNullOrEmpty(f.Status))
        {
            if (f.Status is not ("Success" or "Failed")) throw new DomainException("operations_invalid_filter");
            var succeeded = f.Status == "Success"; query = query.Where(x => x.Succeeded == succeeded);
        }
        if (!string.IsNullOrEmpty(f.Ip)) query = query.Where(x => x.Ip == f.Ip);
        if (!string.IsNullOrEmpty(f.Device)) query = query.Where(x => x.Device == f.Device);
        if (!string.IsNullOrEmpty(f.Browser)) query = query.Where(x => x.Browser == f.Browser);
        if (f.From.HasValue) query = query.Where(x => x.CreatedAt >= f.From.Value);
        if (f.To.HasValue) query = query.Where(x => x.CreatedAt < f.To.Value);
        return PageAsync(query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id), f, now, ct);
    }
    private static async Task<IResult> CrossesAsync([AsParameters] ClientQuery f, System.Security.Claims.ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        f.Validate(); var now = clock.GetUtcNow();
        if (!f.UserId.HasValue) return Results.Ok(new { items = Array.Empty<object>(), total = 0, page = f.Number, pageSize = f.Size, observedAt = now });
        var id = f.UserId.Value;
        if (!await ClientInScopeAsync(db, principal, id, ct)) return Results.NotFound();
        var own = db.ClientSessions.Where(x => x.UserId == id);
        var users = ClientReadModels.Users(db, now, Scope(principal, f.WhiteLabelId)).Where(x => x.Id != id);
        var ipMatches = from s in db.ClientSessions.AsNoTracking()
            where s.UserId != id && s.Ip != "unknown" && own.Any(o => o.Ip == s.Ip)
            group s by new { s.UserId, Value = s.Ip } into g
            select new CrossMatch { UserId = g.Key.UserId, MatchType = "IP", MatchValue = g.Key.Value, FirstSeen = g.Min(x => x.CreatedAt), LastSeen = g.Max(x => x.LastActiveAt) };
        var deviceMatches = from s in db.ClientSessions.AsNoTracking()
            where s.UserId != id && own.Any(o => o.DeviceId == s.DeviceId)
            group s by new { s.UserId, Value = s.DeviceId } into g
            select new CrossMatch { UserId = g.Key.UserId, MatchType = "Device", MatchValue = g.Key.Value, FirstSeen = g.Min(x => x.CreatedAt), LastSeen = g.Max(x => x.LastActiveAt) };
        var emailMatches = db.Users.Where(x => x.Id != id && db.Users.Any(o => o.Id == id && o.NormalizedEmail == x.NormalizedEmail))
            .Select(x => new CrossMatch { UserId = x.Id, MatchType = "Email", MatchValue = x.Email, FirstSeen = x.CreatedAt, LastSeen = x.UpdatedAt });
        var phoneMatches = from d in db.ClientDetails join u in db.Users on d.UserId equals u.Id
            where d.UserId != id && d.Phone != null && db.ClientDetails.Any(o => o.UserId == id && o.Phone == d.Phone)
            select new CrossMatch { UserId = d.UserId, MatchType = "Phone", MatchValue = d.Phone!, FirstSeen = u.CreatedAt, LastSeen = u.UpdatedAt };
        // The same person's clients on other white labels. They are joined with the scoped client set below, so only
        // a platform administrator sees clients of another white label.
        var accountMatches = db.Users.Where(x => x.Id != id && db.Users.Any(o => o.Id == id && o.AccountId == x.AccountId))
            .Select(x => new CrossMatch { UserId = x.Id, MatchType = "Account", MatchValue = x.Email, FirstSeen = x.CreatedAt, LastSeen = x.UpdatedAt });
        var matches = ipMatches.Concat(deviceMatches).Concat(emailMatches).Concat(phoneMatches).Concat(accountMatches);
        var query = from m in matches join u in users on m.UserId equals u.Id
            select new { User = u, m.MatchType, m.MatchValue, m.FirstSeen, m.LastSeen };
        return await PageAsync(query.OrderByDescending(x => x.LastSeen).ThenBy(x => x.User.Id).ThenBy(x => x.MatchType).ThenBy(x => x.MatchValue), f, now, ct);
    }
    private static Task<IResult> RiskAsync([AsParameters] ClientQuery f, System.Security.Claims.ClaimsPrincipal principal, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow(); var users = FilterUsers(ClientReadModels.Users(db, now, Scope(principal, f.WhiteLabelId)), f);
        var query = from a in db.ClientRiskAlerts.AsNoTracking() join u in users on a.UserId equals u.Id
            select new { a.Id, User = u, a.RuleCode, a.Evidence, a.Status, a.Severity, a.CreatedAt, a.LastSeenAt, a.ReviewReason, a.Revision };
        if (!string.IsNullOrEmpty(f.RiskType)) query = query.Where(x => x.RuleCode == f.RiskType);
        if (!string.IsNullOrEmpty(f.Status)) { var status = Parse<RiskStatus>(f.Status); query = query.Where(x => x.Status == status); }
        if (!string.IsNullOrEmpty(f.Severity)) { var severity = Parse<RiskSeverity>(f.Severity); query = query.Where(x => x.Severity == severity); }
        if (f.From.HasValue) query = query.Where(x => x.CreatedAt >= f.From.Value);
        if (f.To.HasValue) query = query.Where(x => x.CreatedAt < f.To.Value);
        return PageAsync(query.OrderByDescending(x => x.LastSeenAt).ThenBy(x => x.Id), f, now, ct);
    }
    private sealed class CrossMatch
    {
        public Guid UserId { get; init; }
        public string MatchType { get; init; } = "";
        public string MatchValue { get; init; } = "";
        public DateTimeOffset FirstSeen { get; init; }
        public DateTimeOffset LastSeen { get; init; }
    }
}
