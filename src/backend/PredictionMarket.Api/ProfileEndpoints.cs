using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public static class ProfileEndpoints
{
    private const int MinimumLeaderboardMarkets = 5;

    public static IEndpointRouteBuilder MapProfileEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/leaderboard", GetLeaderboardAsync).WithTags("Leaderboard");
        endpoints.MapGet("/api/profiles/{handle}", GetPublicProfileAsync).WithTags("Profiles");
        endpoints.MapGet("/api/profiles/{handle}/equity", GetPublicProfileEquityAsync).WithTags("Profiles");

        var account = endpoints.MapGroup("/api/account").WithTags("Account").RequireAuthorization(AuthPolicies.User);
        account.MapPut("/profile", async (UpdateProfileRequest request, ClaimsPrincipal principal,
            PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var profile = await db.UserProfiles.SingleAsync(x => x.UserId == userId, ct);
            var now = clock.GetUtcNow();
            profile.ChangeDisplayName(request.DisplayName, now);
            profile.Update(request.Bio, profile.AvatarUrl, request.IsPublic, now);
            db.OutboxMessages.Add(OutboxMessage.CreateUser("user.profile-updated", userId,
                RealtimePayloadJson.Serialize(new { UserId = userId, profile.DisplayName, profile.Handle, profile.IsPublic }), now));
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAntiforgery();
        return endpoints;
    }

    // The leaderboard and public profiles belong to one white label (ADR 0004): only that white label's clients are
    // ranked, and a handle is resolved within the requested white label.
    private static async Task<IResult> GetLeaderboardAsync(string? period, HttpContext context, PredictionMarketDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var whiteLabelId = WhiteLabelContext.Effective(context);
        if (!await WhiteLabelContext.AcceptsVisitorsAsync(db, whiteLabelId, ct)) return Results.NotFound();
        var normalizedPeriod = period?.Trim().ToLowerInvariant() switch
        {
            "week" => "week",
            "all" => "all",
            _ => "month"
        };
        var now = clock.GetUtcNow();
        var start = normalizedPeriod switch
        {
            "week" => StartOfWeek(now),
            "month" => new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero),
            _ => DateTimeOffset.UnixEpoch
        };
        var leaders = await StandingsAsync(db, start, whiteLabelId, null, ct);
        var quarterMonth = ((now.Month - 1) / 3) * 3 + 1;
        var seasonStart = new DateTimeOffset(now.Year, quarterMonth, 1, 0, 0, 0, TimeSpan.Zero);
        var seasonEnd = seasonStart.AddMonths(3);
        return Results.Ok(new
        {
            Season = new
            {
                Id = $"{seasonStart:yyyy}-q{(quarterMonth - 1) / 3 + 1}",
                Title = $"Демо-сезон · {seasonStart:yyyy} Q{(quarterMonth - 1) / 3 + 1}",
                StartsAt = seasonStart,
                EndsAt = seasonEnd
            },
            Entries = leaders.Where(leader => leader.Rank > 0).OrderBy(leader => leader.Rank).Select(leader => new
            {
                leader.Rank,
                leader.Handle,
                leader.DisplayName,
                leader.AvatarUrl,
                ScoreAtoms = leader.RealizedPnlAtoms,
                leader.RealizedPnlAtoms,
                leader.AccuracyBps,
                leader.SettledMarkets,
                leader.Streak
            })
        });
    }

    private static async Task<IResult> GetPublicProfileAsync(string handle, HttpContext context, PredictionMarketDbContext db,
        CancellationToken ct)
    {
        var whiteLabelId = WhiteLabelContext.Effective(context);
        if (!await WhiteLabelContext.AcceptsVisitorsAsync(db, whiteLabelId, ct)) return Results.NotFound();
        var normalized = handle.Trim().ToLowerInvariant();
        var owner = await (from profile in db.UserProfiles.AsNoTracking()
                           join user in db.Users.AsNoTracking() on profile.UserId equals user.Id
                           where profile.Handle == normalized && profile.WhiteLabelId == whiteLabelId && profile.IsPublic && !user.IsBlocked && !user.Account!.IsBlocked
                           select new { user, profile }).SingleOrDefaultAsync(ct);
        if (owner is null) return Results.NotFound();

        var stats = (await StandingsAsync(db, DateTimeOffset.UnixEpoch, whiteLabelId, owner.user.Id, ct)).SingleOrDefault();
        var recentMarketIds = await (from position in db.Positions.AsNoTracking()
            join wallet in db.WalletAccounts on position.AccountId equals wallet.Id
            join outcome in db.Outcomes on position.OutcomeId equals outcome.Id
            join market in db.Markets on outcome.MarketId equals market.Id
            where wallet.OwnerUserId == owner.user.Id && (market.Status == MarketStatus.Settled || market.Status == MarketStatus.Cancelled)
            select new { market.Id, market.UpdatedAt }).Distinct().OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id)
            .Take(10).Select(x => x.Id).ToArrayAsync(ct);
        var personalRows = await LoadPerformanceAsync(db, DateTimeOffset.UnixEpoch, whiteLabelId, ct, owner.user.Id, recentMarketIds);
        var markets = BuildMarketResults(personalRows).OrderByDescending(x => x.SettledAt).ThenBy(x => x.MarketId);

        return Results.Ok(new
        {
            owner.profile.Handle,
            owner.profile.DisplayName,
            owner.profile.AvatarUrl,
            Bio = owner.profile.Bio ?? string.Empty,
            JoinedAt = owner.user.CreatedAt,
            Stats = new
            {
                ScoreAtoms = stats?.RealizedPnlAtoms ?? 0,
                RealizedPnlAtoms = stats?.RealizedPnlAtoms ?? 0,
                AccuracyBps = stats?.AccuracyBps ?? 0,
                SettledMarkets = stats?.SettledMarkets ?? 0,
                Rank = stats?.Rank ?? 0
            },
            RecentMarkets = markets.Take(10).Select(market => new
            {
                Id = market.MarketId,
                market.MarketId,
                market.MarketSlug,
                MarketTitle = market.Title,
                OutcomeTitle = market.SelectedOutcomeTitle,
                Result = market.RealizedPnlAtoms > 0 ? "won" : "lost",
                Won = market.RealizedPnlAtoms > 0,
                PnlAtoms = market.RealizedPnlAtoms,
                RealizedPnlAtoms = market.RealizedPnlAtoms,
                ResolvedAt = market.SettledAt,
                SettledAt = market.SettledAt
            })
        });
    }

    private static async Task<IResult> GetPublicProfileEquityAsync(string handle, HttpContext context,
        PredictionMarketDbContext db, CancellationToken ct)
    {
        // The series changes when a market settles. A cached curve would disagree with the score on the profile.
        context.Response.Headers.CacheControl = "no-store";
        var normalized = handle.Trim().ToLowerInvariant();
        var whiteLabelId = WhiteLabelContext.Effective(context);
        if (!await WhiteLabelContext.AcceptsVisitorsAsync(db, whiteLabelId, ct)) return Results.NotFound();
        var owner = await (from profile in db.UserProfiles.AsNoTracking()
                           join user in db.Users.AsNoTracking() on profile.UserId equals user.Id
                           where profile.Handle == normalized && profile.WhiteLabelId == whiteLabelId && profile.IsPublic && !user.IsBlocked && !user.Account!.IsBlocked
                           select new { user.Id, profile.Handle, profile.DisplayName, profile.AvatarUrl, user.CreatedAt })
            .SingleOrDefaultAsync(ct);
        if (owner is null) return Results.NotFound();

        var markets = await (from position in db.Positions.AsNoTracking()
                             join outcome in db.Outcomes on position.OutcomeId equals outcome.Id
                             join market in db.Markets on outcome.MarketId equals market.Id
                             join wallet in db.WalletAccounts on position.AccountId equals wallet.Id
                             where wallet.OwnerUserId == owner.Id &&
                                   (market.Status == MarketStatus.Settled || market.Status == MarketStatus.Cancelled)
                             group position by new { market.Id, market.UpdatedAt } into result
                             orderby result.Key.UpdatedAt, result.Key.Id
                             select new { SettledAt = result.Key.UpdatedAt, RealizedPnlAtoms = result.Sum(p => p.RealizedPnlAtoms) }).ToListAsync(ct);
        var points = new List<ProfileEquityPoint>(markets.Count + 1) { new(owner.CreatedAt, 0) };
        long cumulative = 0;
        foreach (var market in markets)
        {
            cumulative = checked(cumulative + market.RealizedPnlAtoms);
            var at = market.SettledAt < owner.CreatedAt ? owner.CreatedAt : market.SettledAt;
            points.Add(new ProfileEquityPoint(at, cumulative));
        }

        return Results.Ok(new ProfileEquityResponse(owner.Handle, points));
    }

    private sealed record Standing(Guid UserId, string Handle, string DisplayName, string? AvatarUrl,
        long RealizedPnlAtoms, int AccuracyBps, int SettledMarkets, int Streak, int Rank);

    private static async Task<List<Standing>> StandingsAsync(PredictionMarketDbContext db, DateTimeOffset start,
        Guid whiteLabelId, Guid? userId, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql())
        {
            var all = BuildLeaders(await LoadPerformanceAsync(db, start, whiteLabelId, ct), 1);
            var rank = 0;
            return all.Select(x => new Standing(x.UserId, x.Handle, x.DisplayName, x.AvatarUrl, x.RealizedPnlAtoms,
                x.AccuracyBps, x.Markets.Count, x.Streak, x.Markets.Count >= MinimumLeaderboardMarkets ? ++rank : 0))
                .Where(x => !userId.HasValue || x.UserId == userId).ToList();
        }
        // Rank complete market totals first; returning one profile never transfers other participants' history.
        var standings = db.Database.SqlQuery<Standing>($"""
            WITH per_market AS (
                SELECT u."Id" AS uid, m."Id" AS mid, m."UpdatedAt" AS settled, sum(p."RealizedPnlAtoms") AS pnl
                FROM positions p JOIN outcomes o ON o."Id"=p."OutcomeId" JOIN markets m ON m."Id"=o."MarketId"
                JOIN wallet_accounts w ON w."Id"=p."AccountId" JOIN users u ON u."Id"=w."OwnerUserId"
                JOIN user_profiles profile ON profile."UserId"=u."Id" JOIN accounts login ON login."Id"=u."AccountId"
                WHERE u."WhiteLabelId"={whiteLabelId} AND profile."IsPublic" AND NOT u."IsBlocked" AND NOT login."IsBlocked"
                  AND m."Status" IN ('Settled','Cancelled') AND m."UpdatedAt">={start}
                GROUP BY u."Id",m."Id",m."UpdatedAt"
            ), streaks AS (
                SELECT *, count(*) FILTER (WHERE pnl<=0) OVER (PARTITION BY uid ORDER BY settled DESC, mid) AS losses
                FROM per_market
            ), totals AS (
                SELECT uid, sum(pnl)::bigint AS total, count(*)::int AS n,
                       10000*(count(*) FILTER (WHERE pnl>0)) AS points, (count(*) FILTER (WHERE losses=0))::int AS streak
                FROM streaks GROUP BY uid
            ), scores AS (
                SELECT *, (points/n + CASE WHEN 2*(points%n)>n OR (2*(points%n)=n AND (points/n)%2=1) THEN 1 ELSE 0 END)::int AS accuracy
                FROM totals
            )
            SELECT uid AS "UserId",profile."Handle",profile."DisplayName",profile."AvatarUrl",total AS "RealizedPnlAtoms",
                   n AS "SettledMarkets",accuracy AS "AccuracyBps",streak AS "Streak",
                   CASE WHEN n>={MinimumLeaderboardMarkets} THEN row_number() OVER
                        (PARTITION BY (n>={MinimumLeaderboardMarkets}) ORDER BY total DESC, accuracy DESC, profile."Handle" COLLATE "C")::int ELSE 0 END AS "Rank"
            FROM scores JOIN user_profiles profile ON profile."UserId"=uid
            """);
        if (userId is { } id) standings = standings.Where(x => x.UserId == id);
        return await standings.ToListAsync(ct);
    }

    private static async Task<List<PerformanceRow>> LoadPerformanceAsync(PredictionMarketDbContext db,
        DateTimeOffset start, Guid whiteLabelId, CancellationToken ct, Guid? userId = null, Guid[]? marketIds = null) =>
        await (from position in db.Positions.AsNoTracking()
               join outcome in db.Outcomes.AsNoTracking() on position.OutcomeId equals outcome.Id
               join market in db.Markets.AsNoTracking() on outcome.MarketId equals market.Id
               join account in db.WalletAccounts.AsNoTracking() on position.AccountId equals account.Id
               join profile in db.UserProfiles.AsNoTracking() on account.OwnerUserId equals profile.UserId
               join user in db.Users.AsNoTracking() on profile.UserId equals user.Id
               where (!userId.HasValue || profile.UserId == userId) && (marketIds == null || marketIds.Contains(market.Id)) &&
                     account.OwnerUserId != null && profile.IsPublic && !user.IsBlocked && !user.Account!.IsBlocked && user.WhiteLabelId == whiteLabelId &&
                     (market.Status == MarketStatus.Settled || market.Status == MarketStatus.Cancelled) && market.UpdatedAt >= start
               select new PerformanceRow(profile.UserId, profile.Handle, profile.DisplayName, profile.AvatarUrl,
                   market.Id, market.Slug, market.Title, market.UpdatedAt, outcome.Id, outcome.Title, position.RealizedPnlAtoms))
            .ToListAsync(ct);

    private static List<LeaderRow> BuildLeaders(IEnumerable<PerformanceRow> rows, int minimumMarkets)
    {
        var leaders = rows.GroupBy(x => new { x.UserId, x.Handle, x.DisplayName, x.AvatarUrl }).Select(group =>
        {
            var markets = BuildMarketResults(group).OrderByDescending(x => x.SettledAt).ToArray();
            var wins = markets.Count(x => x.RealizedPnlAtoms > 0);
            var accuracy = markets.Length == 0 ? 0 : (int)Math.Round(wins * 10_000m / markets.Length);
            var streak = 0;
            foreach (var market in markets)
            {
                if (market.RealizedPnlAtoms <= 0) break;
                streak++;
            }
            return new LeaderRow(group.Key.UserId, group.Key.Handle, group.Key.DisplayName, group.Key.AvatarUrl,
                markets.Sum(x => x.RealizedPnlAtoms), accuracy, streak, markets);
        }).Where(x => x.Markets.Count >= minimumMarkets)
            .OrderByDescending(x => x.RealizedPnlAtoms)
            .ThenByDescending(x => x.AccuracyBps)
            .ThenBy(x => x.Handle, StringComparer.Ordinal)
            .ToList();
        return leaders;
    }

    private static List<MarketResultRow> BuildMarketResults(IEnumerable<PerformanceRow> rows) =>
        rows.GroupBy(x => new { x.MarketId, x.MarketSlug, x.MarketTitle, x.SettledAt }).Select(group =>
        {
            var selected = group.OrderByDescending(x => Math.Abs(x.OutcomePnlAtoms)).ThenBy(x => x.OutcomeTitle, StringComparer.Ordinal).First();
            return new MarketResultRow(group.Key.MarketId, group.Key.MarketSlug, group.Key.MarketTitle,
                group.Key.SettledAt, selected.OutcomeTitle, group.Sum(x => x.OutcomePnlAtoms));
        }).ToList();

    private static DateTimeOffset StartOfWeek(DateTimeOffset value)
    {
        var day = (7 + (int)value.DayOfWeek - (int)DayOfWeek.Monday) % 7;
        return new DateTimeOffset(value.Year, value.Month, value.Day, 0, 0, 0, TimeSpan.Zero).AddDays(-day);
    }

    private sealed record PerformanceRow(Guid UserId, string Handle, string DisplayName, string? AvatarUrl,
        Guid MarketId, string MarketSlug, string MarketTitle, DateTimeOffset SettledAt,
        Guid OutcomeId, string OutcomeTitle, long OutcomePnlAtoms);
    private sealed record MarketResultRow(Guid MarketId, string MarketSlug, string Title, DateTimeOffset SettledAt,
        string SelectedOutcomeTitle, long RealizedPnlAtoms);
    private sealed record LeaderRow(Guid UserId, string Handle, string DisplayName, string? AvatarUrl,
        long RealizedPnlAtoms, int AccuracyBps, int Streak, IReadOnlyList<MarketResultRow> Markets);
    private sealed record ProfileEquityResponse(string Handle, IReadOnlyList<ProfileEquityPoint> Points);
    private sealed record ProfileEquityPoint(DateTimeOffset At, long ScoreAtoms);
}

public sealed record UpdateProfileRequest(string DisplayName, string? Bio, bool IsPublic);
