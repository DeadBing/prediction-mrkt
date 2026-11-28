using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Api;

public static class AdminReadEndpoints
{
    internal const string BlockUserLockSql = "SELECT * FROM users WHERE \"Id\" = {0} FOR UPDATE";
    internal static readonly TimeSpan ReferenceSubscriptionLease = ReferenceSubscriptionHealthPolicy.LeaseDuration;

    public static IEndpointRouteBuilder MapAdminReadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/admin").WithTags("Admin operations").RequireAuthorization(AuthPolicies.Admin);

        // Markets are shared by every white label (ADR 0004): a white-label role may read them, and only clients of
        // its own white label are identified in a market's participant rows.
        admin.MapGet("/dashboard", GetDashboardAsync).RequirePermission(AdminPermissions.PlatformOperations);
        admin.MapGet("/trading-pilot", TradingPilotDashboard.ReadAsync).RequirePermission(AdminPermissions.PlatformOperations);
        admin.MapGet("/events", GetEventsAsync).RequirePermission(AdminPermissions.MarketsRead);
        admin.MapGet("/events/{id:guid}", GetEventAsync).RequirePermission(AdminPermissions.MarketsRead);
        admin.MapGet("/markets/{id:guid}/monitor", GetMarketMonitorPageAsync).RequirePermission(AdminPermissions.MarketsRead);
        admin.MapGet("/resolutions/pending", GetPendingResolutionsAsync).RequirePermission(AdminPermissions.MarketsRead);
        admin.MapGet("/users", GetUsersAsync).RequirePermission(AdminPermissions.PlatformOperations);
        admin.MapGet("/jobs", GetJobsAsync).RequirePermission(AdminPermissions.PlatformOperations);
        admin.MapGet("/economic-calendar", GetEconomicCalendarAsync).RequirePermission(AdminPermissions.PlatformOperations);
        admin.MapGet("/football-odds", GetFootballOddsAsync).RequirePermission(AdminPermissions.PlatformOperations);
        admin.MapGet("/natural/earthquakes", GetNaturalEarthquakesAsync).RequirePermission(AdminPermissions.PlatformOperations);
        admin.MapGet("/natural/weather", GetNaturalWeatherAsync).RequirePermission(AdminPermissions.PlatformOperations);
        admin.MapGet("/natural/config", GetNaturalConfigAsync).RequirePermission(AdminPermissions.PlatformOperations);
        admin.MapGet("/audit", GetAuditAsync).RequirePermission(AdminPermissions.PlatformOperations);
        // Administrators are separate accounts since ADR 0004; a client can no longer be promoted.
        admin.MapPost("/users/{id:guid}/promote-admin", () => Results.Json(new { error = "admin_promotion_retired" },
            statusCode: StatusCodes.Status410Gone)).RequirePermission(AdminPermissions.AdminsManage).RequireAntiforgery();

        admin.MapPost("/users/{id:guid}/block", async (Guid id, AdminActionRequest request, PredictionMarketDbContext db,
            IOrderCommandService orders, System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock, CancellationToken ct) =>
        {
            if (!AdminActionAudit.TryNormalizeReason(request.Reason, out var reason))
                return Results.BadRequest(new
                {
                    error = "admin_reason_required",
                    detail = $"Укажите содержательную причину длиной от 5 до {AdminActionAudit.MaxReasonLength} символов."
                });

            // PlaceAsync holds the same user row through its trading transaction. Once this update commits,
            // every earlier placement has finished and every later placement observes IsBlocked=true.
            await using var blockTransaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var user = await db.Users.FromSqlRaw(BlockUserLockSql, id)
                .SingleOrDefaultAsync(ct);
            if (user is null || !AdminScope.From(principal).Covers(user.WhiteLabelId)) return Results.NotFound();
            var beforeBlocked = user.IsBlocked;
            var now = clock.GetUtcNow();
            user.Block(now);
            db.OutboxMessages.Add(AdminActionAudit.UserAccess(principal.GetUserId(), user.Id, "block", beforeBlocked, user.IsBlocked, reason, now));
            await db.SaveChangesAsync(ct);
            await blockTransaction.CommitAsync(ct);
            db.ChangeTracker.Clear();

            var accountId = await db.WalletAccounts.AsNoTracking().Where(x => x.OwnerUserId == id).Select(x => x.Id).SingleAsync(ct);
            var openOrderIds = await db.Orders.AsNoTracking()
                .Where(x => x.AccountId == accountId && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
                .Select(x => x.Id).ToListAsync(ct);
            foreach (var orderId in openOrderIds) await orders.CancelAsync(accountId, orderId, ct);
            db.ChangeTracker.Clear();
            user = await db.Users.SingleAsync(x => x.Id == id, ct);
            return Results.Ok(new { user.Id, user.IsBlocked, CancelledOrders = openOrderIds.Count });
        }).RequirePermission(AdminPermissions.UsersManage).RequireAntiforgery();

        admin.MapPost("/users/{id:guid}/unblock", async (Guid id, AdminActionRequest request, PredictionMarketDbContext db,
            System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock, CancellationToken ct) =>
        {
            if (!AdminActionAudit.TryNormalizeReason(request.Reason, out var reason))
                return Results.BadRequest(new
                {
                    error = "admin_reason_required",
                    detail = $"Укажите содержательную причину длиной от 5 до {AdminActionAudit.MaxReasonLength} символов."
                });
            var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (user is null || !AdminScope.From(principal).Covers(user.WhiteLabelId)) return Results.NotFound();
            var beforeBlocked = user.IsBlocked;
            var now = clock.GetUtcNow();
            user.Unblock(now);
            db.OutboxMessages.Add(AdminActionAudit.UserAccess(principal.GetUserId(), user.Id, "unblock", beforeBlocked, user.IsBlocked, reason, now));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { user.Id, user.IsBlocked });
        }).RequirePermission(AdminPermissions.UsersManage).RequireAntiforgery();

        admin.MapPost("/accounts/{id:guid}/block", (Guid id, AdminActionRequest request, HttpContext http,
            PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct) => SetAccountBlockedAsync(id, true, request, http, db, clock, ct))
            .RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();
        admin.MapPost("/accounts/{id:guid}/unblock", (Guid id, AdminActionRequest request, HttpContext http,
            PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct) => SetAccountBlockedAsync(id, false, request, http, db, clock, ct))
            .RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();
        return endpoints;
    }

    private static async Task<IResult> SetAccountBlockedAsync(Guid id, bool blocked, AdminActionRequest request, HttpContext http,
        PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!AdminActionAudit.TryNormalizeReason(request.Reason, out var reason)) return Results.BadRequest(new { error = "admin_reason_required" });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var account = db.Database.IsNpgsql() ? await db.Accounts.FromSqlInterpolated($"""SELECT * FROM accounts WHERE "Id" = {id} FOR UPDATE""").SingleOrDefaultAsync(ct)
            : await db.Accounts.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (account is null) return Results.NotFound();
        var before = account.IsBlocked;
        var now = clock.GetUtcNow();
        if (blocked) account.Block(now); else account.Unblock(now);
        if (blocked)
        {
            var sessions = await db.ClientSessions.Where(s => s.RevokedAt == null && db.Users.Any(u => u.Id == s.UserId && u.AccountId == id)).ToListAsync(ct);
            foreach (var session in sessions) session.Revoke(now);
        }
        db.OutboxMessages.Add(PredictionMarket.Domain.Integration.OutboxMessage.CreateSystem("admin.account-access", System.Text.Json.JsonSerializer.Serialize(new {
            actorId = http.User.GetUserId(), entityType = "login-account", entityId = id, action = blocked ? "block" : "unblock", reason,
            before = before ? "blocked" : "active", after = blocked ? "blocked" : "active", timestamp = now }), now));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { account.Id, account.IsBlocked });
    }

    private static async Task<IResult> GetDashboardAsync(
        PredictionMarketDbContext db,
        TimeProvider clock,
        IConfiguration configuration,
        CancellationToken ct)
    {
        var markets = await LoadMarketSummariesAsync(db, 8, ct);
        var resolutionReadAt = clock.GetUtcNow();
        var resolutions = await LoadResolutionCandidatesAsync(db, resolutionReadAt, 5, ct);
        var resolutionCount = await ManualResolutionMarkets(db, resolutionReadAt).CountAsync(ct);
        var jobs = await LoadJobsAsync(db, clock.GetUtcNow(), configuration, ct);
        var userCount = await db.Users.CountAsync(x => x.Role == UserRole.User, ct);
        var openMarketCount = await db.Markets.CountAsync(x => x.Status == MarketStatus.Open, ct);
        var fillVolume = await db.Fills.SumAsync(x => (long?)x.GrossAtoms, ct) ?? 0;
        var openOrders = await db.Orders.CountAsync(x => x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled, ct);
        var settlementQueue = await db.Markets.CountAsync(x => x.Status == MarketStatus.Resolving || x.Status == MarketStatus.Settling, ct);
        var failedMm = await db.MarketMakerStates.CountAsync(x => x.ConsecutiveErrors > 0, ct);
        var ledgerDrift = await db.LedgerEntries.SumAsync(x => (long?)x.AmountAtoms, ct) ?? 0;
        var outboxMaxAttempts = GetOutboxMaxAttempts(configuration);
        var deadLetters = await db.OutboxMessages.CountAsync(
            x => x.ProcessedAt == null && x.Attempts >= outboxMaxAttempts, ct);
        var oldestOutbox = await db.OutboxMessages.Where(x => x.ProcessedAt == null &&
                x.Audience != OutboxAudience.System && x.Attempts < outboxMaxAttempts)
            .MinAsync(x => (DateTimeOffset?)x.OccurredAt, ct);
        var now = clock.GetUtcNow();
        var outboxLag = oldestOutbox is null ? 0 : Math.Max(0, (int)(now - oldestOutbox.Value).TotalSeconds);

        var metrics = new object[]
        {
            Metric("Рынки в эфире", openMarketCount.ToString(CultureInfo.InvariantCulture), "live", "текущий снимок", [openMarketCount]),
            Metric("Открытые заявки", openOrders.ToString("N0", CultureInfo.InvariantCulture), "GTC + частичные", "текущий снимок", [openOrders]),
            Metric("Оборот", FormatVusd(fillVolume), "VUSD", "за всё время", [0]),
            Metric("Пользователи", userCount.ToString(CultureInfo.InvariantCulture), "зарегистрировано", "без системных счетов", [userCount])
        };
        object[] queues =
        {
            Queue("resolution", "Ждут решения", "Закрытые рынки и preview результата", resolutionCount, "ручная очередь", resolutionCount > 0 ? "warning" : "positive", "/resolution"),
            Queue("settlement", "Очередь расчёта", "Подтверждённые payout-векторы", settlementQueue, "worker cycle", settlementQueue > 0 ? "info" : "positive", "/jobs"),
            Queue("outbox", "Dead letters", "Realtime-события после исчерпания попыток", deadLetters, "ручной разбор", deadLetters > 0 ? "danger" : "positive", "/jobs"),
            Queue("jobs", "Ошибки ликвидности", "MM kill switch и повторные попытки", failedMm, "текущие ошибки", failedMm > 0 ? "danger" : "positive", "/jobs"),
            Queue("users", "Пользователи", "Контроль блокировок и резервов", userCount, "текущий снимок", "neutral", "/users")
        };
        var quoteAlert = await LoadReferenceSubscriptionAlertAsync(db, configuration, now, ct);
        if (quoteAlert.Status != "healthy")
            queues =
            [
                Queue("reference-quotes", "Котировки Twelve Data", quoteAlert.Detail ?? "Поток котировок деградировал",
                    quoteAlert.FallbackCount, "запасной REST",
                    quoteAlert.Status == "failed" ? "danger" : "warning", "/jobs"),
                .. queues
            ];

        return Results.Ok(new
        {
            Metrics = metrics,
            Queues = queues,
            LiveMarkets = markets,
            Resolutions = resolutions,
            Jobs = jobs,
            Platform = new
            {
                Status = ledgerDrift == 0 && failedMm == 0 && deadLetters == 0 ? "operational" : "degraded",
                LedgerDriftAtoms = ledgerDrift,
                LedgerDriftVusd = MarketConstants.AtomsToVusd(ledgerDrift),
                OutboxLagSeconds = outboxLag,
                OutboxDeadLetters = deadLetters,
                MatchingP95Ms = 0,
                ActiveConnections = 0
            }
        });
    }

    /// <summary>
    /// The admin catalog is a bounded newest-first snapshot. Hourly windows would otherwise crowd out every other
    /// family, so <paramref name="type"/> selects the matching events before the 200-row cap is applied.
    /// </summary>
    internal static async Task<IResult> GetEventsAsync(string? type, PredictionMarketDbContext db, CancellationToken ct)
    {
        if (!TryParseAdminEventType(type, out var typeFilter))
            return Results.BadRequest(new { error = "unknown_event_type" });
        return Results.Ok(await LoadEventsAsync(db, ct, type: typeFilter));
    }

    private static async Task<IResult> GetEventAsync(Guid id, PredictionMarketDbContext db, CancellationToken ct)
    {
        var rows = await LoadEventsAsync(db, ct, id);
        return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
    }

    private static Task<IResult> GetMarketMonitorPageAsync(
        Guid id,
        int? openOrdersPage,
        int? openOrdersPageSize,
        System.Security.Claims.ClaimsPrincipal principal,
        PredictionMarketDbContext db,
        IConfiguration configuration,
        CancellationToken ct) =>
        BuildMarketMonitorAsync(id, openOrdersPage ?? 1, openOrdersPageSize ?? 50, db, configuration, ct,
            AdminScope.From(principal).ClientFilter(null), AdminScope.From(principal).Has(AdminPermissions.PlatformMarketMaking));

    internal static Task<IResult> GetMarketMonitorAsync(
        Guid id,
        PredictionMarketDbContext db,
        IConfiguration configuration,
        CancellationToken ct) =>
        BuildMarketMonitorAsync(id, 1, 200, db, configuration, ct);

    internal static Task<IResult> GetMarketMonitorAsync(
        Guid id,
        int openOrdersPage,
        int openOrdersPageSize,
        PredictionMarketDbContext db,
        IConfiguration configuration,
        CancellationToken ct) =>
        BuildMarketMonitorAsync(id, openOrdersPage, openOrdersPageSize, db, configuration, ct);

    private static async Task<IResult> BuildMarketMonitorAsync(
        Guid id,
        int requestedOpenOrdersPage,
        int requestedOpenOrdersPageSize,
        PredictionMarketDbContext db,
        IConfiguration configuration,
        CancellationToken ct,
        Guid? identifiedWhiteLabelId = null, bool mayReadMarketMaking = true)
    {
        await using var snapshotTransaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct)
            : null;
        var marketRows = await LoadMarketSummariesAsync(db, 200, ct, id);
        var summary = marketRows.SingleOrDefault();
        if (summary is null) return Results.NotFound();

        var market = await db.Markets.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        var outcomes = await db.Outcomes.AsNoTracking().Where(x => x.MarketId == id).OrderBy(x => x.SortOrder).ToListAsync(ct);
        var primary = outcomes.First();
        var openOrderQuery = db.Orders.AsNoTracking()
            .Where(x => x.MarketId == id && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled));
        var bookRows = await openOrderQuery
            .Select(x => new
            {
                x.OutcomeId,
                x.Side,
                x.LimitPriceAtoms,
                Remaining = x.Quantity - x.FilledQuantity
            })
            .ToListAsync(ct);
        var openOrdersPageSize = Math.Clamp(requestedOpenOrdersPageSize, 1, 200);
        var openOrdersTotal = bookRows.Count;
        var openOrdersTotalPages = Math.Max(1, (openOrdersTotal + openOrdersPageSize - 1) / openOrdersPageSize);
        var openOrdersPage = Math.Clamp(requestedOpenOrdersPage, 1, openOrdersTotalPages);
        var openOrders = await openOrderQuery
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.BookSequence)
            .ThenByDescending(x => x.Id)
            .Skip((openOrdersPage - 1) * openOrdersPageSize)
            .Take(openOrdersPageSize)
            .ToListAsync(ct);
        var openOrderHumanParticipantsTotal = await (from order in openOrderQuery
                                                     join account in db.WalletAccounts.AsNoTracking()
                                                         on order.AccountId equals account.Id
                                                     where account.OwnerUserId.HasValue
                                                     select account.OwnerUserId!.Value)
            .Distinct().CountAsync(ct);
        var books = outcomes.Select(outcome =>
        {
            var outcomeOrders = bookRows.Where(x => x.OutcomeId == outcome.Id).ToArray();
            var bids = Levels(outcomeOrders.Where(x => x.Side == OrderSide.Buy).Select(x => (x.LimitPriceAtoms, x.Remaining)), true);
            var asks = Levels(outcomeOrders.Where(x => x.Side == OrderSide.Sell).Select(x => (x.LimitPriceAtoms, x.Remaining)), false);
            return new
            {
                OutcomeId = outcome.Id, outcome.Slug, outcome.Title, outcome.SortOrder,
                BestBidAtoms = outcomeOrders.Where(x => x.Side == OrderSide.Buy).Select(x => (int?)x.LimitPriceAtoms).Max(),
                BestAskAtoms = outcomeOrders.Where(x => x.Side == OrderSide.Sell).Select(x => (int?)x.LimitPriceAtoms).Min(),
                Bids = bids, Asks = asks
            };
        }).ToArray();
        var primaryBook = books[0];
        var bids = primaryBook.Bids;
        var asks = primaryBook.Asks;
        var fills = await db.Fills.AsNoTracking().Where(x => x.MarketId == id)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.MatchSequence)
            .ThenByDescending(x => x.ExecutionIndex)
            .ThenByDescending(x => x.Id)
            .Take(50).ToListAsync(ct);
        var primaryFills = fills.Where(x => x.OutcomeId == primary.Id)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.MatchSequence).ThenBy(x => x.ExecutionIndex).ThenBy(x => x.Id)
            .ToArray();
        var outcomeById = outcomes.ToDictionary(x => x.Id);
        var executionOrderIds = fills.SelectMany(x => new[] { x.MakerOrderId, x.TakerOrderId }).Distinct().ToArray();
        var executionAccounts = await db.Orders.AsNoTracking().Where(x => executionOrderIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.AccountId, ct);
        var accountIds = openOrders.Select(x => x.AccountId).Concat(executionAccounts.Values).Distinct().ToArray();
        var accounts = await db.WalletAccounts.AsNoTracking().Where(x => accountIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var ownerUserIds = accounts.Values.Where(x => x.OwnerUserId.HasValue).Select(x => x.OwnerUserId!.Value).Distinct().ToArray();
        var userRows = await (from user in db.Users.AsNoTracking()
                              join profile in db.UserProfiles.AsNoTracking() on user.Id equals profile.UserId
                              where ownerUserIds.Contains(user.Id) &&
                                    (identifiedWhiteLabelId == null || user.WhiteLabelId == identifiedWhiteLabelId)
                              select new AdminUserIdentityRow(user.Id, profile.DisplayName, profile.Handle, user.Email))
            .ToDictionaryAsync(x => x.Id, ct);

        AdminActorRow? Actor(Guid accountId)
        {
            if (!accounts.TryGetValue(accountId, out var account)) return null;
            var user = account.OwnerUserId is Guid userId ? userRows.GetValueOrDefault(userId) : null;
            if ((identifiedWhiteLabelId.HasValue || !mayReadMarketMaking) && user is null) return null;
            return new AdminActorRow(account.Id, account.Kind.ToString(), account.Name, user);
        }

        static string ActorLabel(AdminActorRow? actor, string fallback) =>
            actor?.User?.DisplayName ?? actor?.AccountName ?? fallback;
        var config = identifiedWhiteLabelId.HasValue || !mayReadMarketMaking ? null : await db.MarketMakerConfigs.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == id, ct);
        var state = !mayReadMarketMaking || identifiedWhiteLabelId.HasValue ? null : await db.MarketMakerStates.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == id, ct);
        var collateral = await db.MarketCollaterals.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == id, ct);
        var mmWallet = config is null ? null : await db.WalletAccounts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == config.SystemAccountId, ct);
        var eligibleSystemAccounts = await db.WalletAccounts.AsNoTracking().Where(x => mayReadMarketMaking && !identifiedWhiteLabelId.HasValue && x.Kind == WalletAccountKind.SystemMarketMaker)
            .OrderBy(x => x.CreatedAt).Select(x => new { x.Id, x.Name, x.AvailableAtoms, x.ReservedAtoms }).ToListAsync(ct);
        var mmPositions = config is null ? [] : await db.Positions.AsNoTracking()
            .Where(x => x.AccountId == config.SystemAccountId && outcomes.Select(o => o.Id).Contains(x.OutcomeId)).ToListAsync(ct);
        var bestBid = bids.FirstOrDefault()?.Price ?? 0;
        var bestAsk = asks.FirstOrDefault()?.Price ?? 0;
        var fair = bestBid > 0 && bestAsk > 0 ? (bestBid + bestAsk) / 2m : primary.InitialProbabilityBps / 100m;

        var response = Results.Ok(new
        {
            Market = summary,
            Sequence = market.BookVersion,
            CollateralAtoms = collateral?.LockedAtoms ?? 0,
            CollateralVusd = MarketConstants.AtomsToVusd(collateral?.LockedAtoms ?? 0),
            MintedPairs = collateral?.OutstandingSets ?? 0,
            Spread = bestBid > 0 && bestAsk > 0 ? bestAsk - bestBid : 0,
            Books = books,
            // Compatibility aliases for the current binary monitor. Exact N-outcome data lives in Books.
            YesBids = bids,
            YesAsks = asks,
            VolumePoints = primaryFills.Select(fill => (double)fill.Quantity).ToArray(),
            ProbabilityPoints = primaryFills.Select(fill => (double)(fill.PriceAtoms / 100m)).ToArray(),
            OpenOrdersTotal = openOrdersTotal,
            OpenOrdersPage = openOrdersPage,
            OpenOrdersPageSize = openOrdersPageSize,
            OpenOrdersHasMore = openOrdersPage < openOrdersTotalPages,
            OpenOrderHumanParticipantsTotal = openOrderHumanParticipantsTotal,
            OpenOrders = openOrders.Select(order =>
            {
                var actor = Actor(order.AccountId);
                return new
                {
                    order.Id,
                    order.OutcomeId,
                    OutcomeTitle = outcomeById.GetValueOrDefault(order.OutcomeId)?.Title ?? "Неизвестный исход",
                    Side = order.Side.ToString(),
                    Source = order.Source.ToString(),
                    TimeInForce = order.TimeInForce.ToString(),
                    Status = order.Status.ToString(),
                    order.LimitPriceAtoms,
                    PriceAtoms = order.LimitPriceAtoms,
                    Price = order.LimitPriceAtoms / 100m,
                    order.Quantity,
                    order.FilledQuantity,
                    RemainingQuantity = order.Quantity - order.FilledQuantity,
                    order.CreatedAt,
                    AccountId = actor?.AccountId,
                    AccountKind = actor?.AccountKind ?? "ExternalParticipant",
                    AccountName = actor?.AccountName,
                    User = actor?.User
                };
            }).ToArray(),
            Fills = fills.Select(fill =>
            {
                var makerActor = Actor(executionAccounts.GetValueOrDefault(fill.MakerOrderId));
                var takerActor = Actor(executionAccounts.GetValueOrDefault(fill.TakerOrderId));
                return new
                {
                    fill.Id,
                    Time = fill.CreatedAt,
                    fill.OutcomeId,
                    OutcomeTitle = outcomeById.GetValueOrDefault(fill.OutcomeId)?.Title ?? "Неизвестный исход",
                    Outcome = outcomeById.GetValueOrDefault(fill.OutcomeId)?.Title ?? "Неизвестный исход",
                    fill.PriceAtoms,
                    Price = fill.PriceAtoms / 100m,
                    fill.Quantity,
                    Kind = fill.Kind.ToString(),
                    fill.ExecutionGroupId,
                    fill.MatchSequence,
                    fill.ExecutionIndex,
                    fill.BuyerFeeAtoms,
                    fill.SellerFeeAtoms,
                    fill.MakerFeeRate,
                    fill.TakerFeeRate,
                    fill.FeeProfileId,
                    fill.FeeProfileRevision,
                    fill.BuyerFeeProfileId, fill.BuyerFeeProfileRevision, fill.BuyerFeeModel, fill.BuyerAppliedFeeRate,
                    fill.SellerFeeProfileId, fill.SellerFeeProfileRevision, fill.SellerFeeModel, fill.SellerAppliedFeeRate,
                    MakerFeeAtoms = fill.BuyOrderId == fill.MakerOrderId ? fill.BuyerFeeAtoms : fill.SellerFeeAtoms,
                    TakerFeeAtoms = fill.BuyOrderId == fill.TakerOrderId ? fill.BuyerFeeAtoms : fill.SellerFeeAtoms,
                    Maker = ActorLabel(makerActor, "Participant"),
                    Taker = ActorLabel(takerActor, "Participant"),
                    MakerActor = makerActor,
                    TakerActor = takerActor
                };
            }).ToArray(),
            Mm = new
            {
                RuntimeEnabled = MarketMakerRuntimeOptions.Read(configuration).Enabled,
                SystemAccountId = config?.SystemAccountId,
                Enabled = config?.Enabled ?? false,
                Strategy = config is null ? "disabled" : "normalized-depth",
                FairValue = fair,
                TargetSpread = (config?.SpreadAtoms ?? 0) / 100m,
                OrderSize = config?.QuoteSize ?? 0,
                MaxInventory = config?.MaxInventoryPerOutcome ?? 0,
                CurrentYesInventory = mmPositions.SingleOrDefault(x => x.OutcomeId == primary.Id)?.Quantity ?? 0,
                CurrentNoInventory = outcomes.Count > 1 ? mmPositions.SingleOrDefault(x => x.OutcomeId == outcomes[1].Id)?.Quantity ?? 0 : 0,
                Inventories = outcomes.Select(outcome => new
                {
                    OutcomeId = outcome.Id, outcome.Title, outcome.SortOrder,
                    Quantity = mmPositions.SingleOrDefault(position => position.OutcomeId == outcome.Id)?.Quantity ?? 0,
                    ReservedQuantity = mmPositions.SingleOrDefault(position => position.OutcomeId == outcome.Id)?.ReservedQuantity ?? 0
                }),
                TreasuryLimitAtoms = config?.MaxCashBudgetAtoms ?? 0,
                TreasuryLimitVusd = MarketConstants.AtomsToVusd(config?.MaxCashBudgetAtoms ?? 0),
                TreasuryUsedAtoms = mmWallet?.ReservedAtoms ?? 0,
                TreasuryUsedVusd = MarketConstants.AtomsToVusd(mmWallet?.ReservedAtoms ?? 0),
                LastHeartbeat = state?.LastRefreshAt ?? state?.UpdatedAt ?? market.UpdatedAt
            },
            EligibleSystemAccounts = eligibleSystemAccounts
        });
        if (snapshotTransaction is not null) await snapshotTransaction.CommitAsync(ct);
        return response;
    }

    private static async Task<IResult> GetPendingResolutionsAsync(
        PredictionMarketDbContext db,
        TimeProvider clock,
        CancellationToken ct) =>
        Results.Ok(await LoadResolutionCandidatesAsync(db, clock.GetUtcNow(), 100, ct));

    private static async Task<IResult> GetUsersAsync(string? q, PredictionMarketDbContext db, CancellationToken ct)
    {
        var usersQuery = from user in db.Users.AsNoTracking()
                         join profile in db.UserProfiles.AsNoTracking() on user.Id equals profile.UserId
                         join wallet in db.WalletAccounts.AsNoTracking() on user.Id equals wallet.OwnerUserId
                         select new { user, profile, wallet };
        if (!string.IsNullOrWhiteSpace(q))
        {
            var normalized = q.Trim().ToLowerInvariant();
            var hasUserId = Guid.TryParse(normalized, out var userId);
            usersQuery = usersQuery.Where(row =>
                row.user.Email.ToLower().Contains(normalized) ||
                row.profile.DisplayName.ToLower().Contains(normalized) ||
                row.profile.Handle.ToLower().Contains(normalized) ||
                (hasUserId && row.user.Id == userId));
        }
        var baseRows = await usersQuery.OrderByDescending(row => row.user.CreatedAt).Take(200).ToListAsync(ct);
        var accountIds = baseRows.Select(x => x.wallet.Id).ToArray();
        var openOrders = await db.Orders.AsNoTracking().Where(x => accountIds.Contains(x.AccountId) &&
                (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
            .GroupBy(x => x.AccountId).Select(x => new { AccountId = x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.AccountId, x => x.Count, ct);
        var marketCounts = await db.Orders.AsNoTracking().Where(x => accountIds.Contains(x.AccountId)).GroupBy(x => x.AccountId)
            .Select(x => new { AccountId = x.Key, Count = x.Select(y => y.MarketId).Distinct().Count() })
            .ToDictionaryAsync(x => x.AccountId, x => x.Count, ct);
        return Results.Ok(baseRows.Select(row => new
        {
            row.user.Id,
            row.profile.DisplayName,
            row.user.Email,
            row.user.Role,
            row.user.PasswordLoginEnabled,
            Initials = Initials(row.profile.DisplayName),
            Status = row.user.IsBlocked ? "blocked" : "active",
            BalanceAtoms = row.wallet.AvailableAtoms,
            BalanceVusd = MarketConstants.AtomsToVusd(row.wallet.AvailableAtoms),
            ReservedAtoms = row.wallet.ReservedAtoms,
            ReservedVusd = MarketConstants.AtomsToVusd(row.wallet.ReservedAtoms),
            OpenOrders = openOrders.GetValueOrDefault(row.wallet.Id),
            Markets = marketCounts.GetValueOrDefault(row.wallet.Id),
            JoinedAt = row.user.CreatedAt,
            Flag = row.user.IsBlocked ? "Заблокирован администратором" : null
        }));
    }

    private static async Task<IResult> GetJobsAsync(
        PredictionMarketDbContext db,
        TimeProvider clock,
        IConfiguration configuration,
        CancellationToken ct) =>
        Results.Ok(await LoadJobsAsync(db, clock.GetUtcNow(), configuration, ct));

    private static async Task<IResult> GetEconomicCalendarAsync(
        string? status,
        int? limit,
        PredictionMarketDbContext db,
        CancellationToken ct)
    {
        EconomicReleaseStatus? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<EconomicReleaseStatus>(status, ignoreCase: true, out var parsed))
                return Results.BadRequest(new { error = "unknown_release_status" });
            statusFilter = parsed;
        }

        return Results.Ok(await LoadEconomicCalendarAsync(db, statusFilter, Math.Clamp(limit ?? 100, 1, 500), ct));
    }

    private static async Task<IResult> GetFootballOddsAsync(
        string? status,
        int? limit,
        int? offset,
        bool? protocolQueue,
        bool? awaitingConfirmation,
        PredictionMarketDbContext db,
        CancellationToken ct)
    {
        FootballMatchStatus? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<FootballMatchStatus>(status, ignoreCase: true, out var parsed))
                return Results.BadRequest(new { error = "unknown_football_status" });
            statusFilter = parsed;
        }

        return Results.Ok(await LoadFootballOddsAsync(db, statusFilter, Math.Clamp(limit ?? 100, 1, 500), ct,
            protocolQueue == true, Math.Max(0, offset ?? 0), awaitingConfirmation));
    }

    private static async Task<IResult> GetNaturalEarthquakesAsync(
        string? status,
        int? limit,
        PredictionMarketDbContext db,
        CancellationToken ct)
    {
        NaturalOccurrenceStatus? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<NaturalOccurrenceStatus>(status, ignoreCase: true, out var parsed))
                return Results.BadRequest(new { error = "unknown_occurrence_status" });
            statusFilter = parsed;
        }

        return Results.Ok(await LoadNaturalEarthquakesAsync(db, statusFilter, Math.Clamp(limit ?? 100, 1, 500), ct));
    }

    internal static async Task<object> LoadNaturalEarthquakesAsync(
        PredictionMarketDbContext db,
        NaturalOccurrenceStatus? statusFilter,
        int take,
        CancellationToken ct)
    {
        var query = db.NaturalEarthquakeOccurrences.AsNoTracking();
        if (statusFilter.HasValue) query = query.Where(x => x.Status == statusFilter.Value);
        var occurrences = await query.OrderByDescending(x => x.PeriodStart).ThenBy(x => x.CountryCode)
            .Take(take)
            .Select(x => new
            {
                x.Id,
                x.Provider,
                x.CountryCode,
                x.PeriodStart,
                x.PeriodEnd,
                x.CalculatedMagnitude,
                x.CalculatedCount,
                x.MinimumMagnitude,
                x.MagnitudeRawProbabilityBps,
                x.MagnitudeBaseProbabilityBps,
                x.CountRawProbabilityBps,
                x.CountBaseProbabilityBps,
                MagnitudeThresholdSource = x.MagnitudeThresholdSource.ToString(),
                CountThresholdSource = x.CountThresholdSource.ToString(),
                x.HistoryStart,
                x.HistoryEnd,
                x.HistoryMonths,
                x.GeoVersion,
                Status = x.Status.ToString(),
                x.PredictionEventId,
                x.MagnitudeConditionMetAt,
                x.MagnitudeTriggerEventId,
                x.CountConditionMetAt,
                x.ObservedMaximumMagnitude,
                x.ObservedCount,
                x.ObservedAt,
                x.MagnitudeResult,
                x.CountResult,
                x.SourceUrl,
                x.VerificationSourceUrl,
                x.MarketsCreatedAt,
                x.ResolvedAt,
                x.Attempts,
                x.LastAttemptAt,
                x.NextAttemptAt,
                x.LastError
            })
            .ToListAsync(ct);
        var ingestion = await db.NaturalEarthquakeIngestions.AsNoTracking()
            .OrderByDescending(x => x.WindowStart)
            .Take(30)
            .Select(x => new
            {
                x.Provider,
                x.WindowStart,
                x.WindowEnd,
                x.GeoVersion,
                x.MinimumMagnitude,
                x.EventsStored,
                x.CompletedAt,
                x.LastSuccessAt,
                x.Attempts,
                x.NextAttemptAt,
                x.LastError
            })
            .ToListAsync(ct);
        return new
        {
            Occurrences = occurrences,
            Ingestion = ingestion,
            ObservationCount = await db.NaturalEarthquakeObservations.CountAsync(ct)
        };
    }

    private static async Task<IResult> GetNaturalWeatherAsync(
        string? status,
        int? limit,
        PredictionMarketDbContext db,
        CancellationToken ct)
    {
        NaturalOccurrenceStatus? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<NaturalOccurrenceStatus>(status, ignoreCase: true, out var parsed))
                return Results.BadRequest(new { error = "unknown_occurrence_status" });
            statusFilter = parsed;
        }

        return Results.Ok(await LoadNaturalWeatherAsync(db, statusFilter, Math.Clamp(limit ?? 100, 1, 500), ct));
    }

    internal static async Task<object> LoadNaturalWeatherAsync(
        PredictionMarketDbContext db,
        NaturalOccurrenceStatus? statusFilter,
        int take,
        CancellationToken ct)
    {
        var query = db.NaturalWeatherOccurrences.AsNoTracking();
        if (statusFilter.HasValue) query = query.Where(x => x.Status == statusFilter.Value);
        var occurrences = await query.OrderByDescending(x => x.TargetDate).ThenBy(x => x.CityCode)
            .Take(take)
            .Select(x => new
            {
                x.Id,
                x.Provider,
                x.CityCode,
                x.TargetDate,
                x.TimeZoneId,
                x.LocalDayStart,
                x.LocalDayEnd,
                x.Latitude,
                x.Longitude,
                x.Elevation,
                x.CellSelection,
                x.TemperatureUnit,
                x.EnsembleModel,
                x.ForecastMaximumCelsius,
                x.ForecastMinimumCelsius,
                x.MaximumThresholdCelsius,
                x.MinimumThresholdCelsius,
                x.MaximumRawProbabilityBps,
                x.MaximumBaseProbabilityBps,
                x.MinimumRawProbabilityBps,
                x.MinimumBaseProbabilityBps,
                ProbabilitySource = x.ProbabilitySource.ToString(),
                FallbackReason = x.FallbackReason.ToString(),
                x.FallbackDetail,
                x.EnsembleMembers,
                Status = x.Status.ToString(),
                x.PredictionEventId,
                x.ActualMaximumCelsius,
                x.ActualMinimumCelsius,
                x.ActualObservedAt,
                x.MaximumResult,
                x.MinimumResult,
                x.ForecastSourceUrl,
                x.EnsembleSourceUrl,
                x.SettlementSourceUrl,
                x.VerificationSourceUrl,
                x.MarketsCreatedAt,
                x.ResolvedAt,
                x.Attempts,
                x.LastAttemptAt,
                x.NextAttemptAt,
                x.LastError
            })
            .ToListAsync(ct);
        return new { Occurrences = occurrences };
    }

    /// <summary>
    /// The configuration rows an operator can change: which countries and cities the automation may open the next
    /// occurrence for. Both lists are stored so the coverage can grow without a deployment.
    /// </summary>
    private static async Task<IResult> GetNaturalConfigAsync(
        PredictionMarketDbContext db,
        INaturalCountryLocator locator,
        CancellationToken ct) =>
        Results.Ok(await LoadNaturalConfigAsync(db, locator, ct));

    /// <summary>
    /// The coverage tables an operator can toggle, plus the running binary's boundary-dataset identity. Locative
    /// phrases stay off this payload: they are authored into market copy and are not an activation control.
    /// </summary>
    internal static async Task<object> LoadNaturalConfigAsync(
        PredictionMarketDbContext db,
        INaturalCountryLocator locator,
        CancellationToken ct) =>
        new
        {
            locator.GeoVersion,
            Countries = await db.NaturalEarthquakeCountries.AsNoTracking()
                .OrderBy(x => x.SortOrder).ThenBy(x => x.Code)
                .Select(x => new { x.Id, x.Code, x.NameEn, x.NameRu, x.IsActive, x.SortOrder, x.UpdatedAt })
                .ToListAsync(ct),
            Cities = await db.NaturalWeatherCities.AsNoTracking()
                .OrderBy(x => x.SortOrder).ThenBy(x => x.Code)
                .Select(x => new
                {
                    x.Id, x.Code, x.CityNameEn, x.CityNameRu, x.CountryNameEn, x.CountryNameRu, x.CountryCode,
                    x.OpenMeteoLocationId, x.Latitude, x.Longitude, x.Elevation, x.TimeZoneId, x.IsActive, x.SortOrder,
                    x.UpdatedAt
                })
                .ToListAsync(ct)
        };

    internal static async Task<object> LoadEconomicCalendarAsync(
        PredictionMarketDbContext db,
        EconomicReleaseStatus? statusFilter,
        int take,
        CancellationToken ct)
    {
        var query = db.EconomicReleases.AsNoTracking();
        if (statusFilter.HasValue) query = query.Where(x => x.Status == statusFilter.Value);
        var releases = await query.OrderByDescending(x => x.PublishTime).ThenBy(x => x.ExternalId)
            .Take(take)
            .Select(x => new
            {
                x.Id,
                Provider = x.Provider,
                x.ExternalId,
                x.EventName,
                Country = x.Country.ToString(),
                x.Currency,
                EventType = x.EventType.ToString(),
                Impact = "High",
                x.PublishTime,
                x.ForecastValueRaw,
                x.ForecastValueNum,
                x.PreviousValueRaw,
                x.PreviousValueNum,
                x.ActualValueRaw,
                x.ActualValueNum,
                x.ObservedPreviousValueRaw,
                x.ObservedPreviousValueNum,
                Status = x.Status.ToString(),
                Result = x.Result == null ? null : x.Result.ToString(),
                x.EpsilonUsed,
                x.SkipReason,
                x.ProviderDriftNote,
                x.PredictionEventId,
                x.SourceUrl,
                x.VerificationSourceUrl,
                x.MarketsCreatedAt,
                x.ActualObservedAt,
                x.ResolvedAt,
                x.Attempts,
                x.NextAttemptAt,
                x.LastError,
                x.CreatedAt,
                x.UpdatedAt
            })
            .ToListAsync(ct);

        var releaseIds = releases.Select(release => release.Id).ToArray();
        var links = await (from link in db.EconomicReleaseMarkets.AsNoTracking()
                          join market in db.Markets.AsNoTracking() on link.MarketId equals market.Id
                          where releaseIds.Contains(link.ReleaseId)
                          select new
                          {
                              link.ReleaseId,
                              link.MarketId,
                              Variant = link.Variant.ToString(),
                              link.ResolutionId,
                              Review = db.Set<ResolutionCorrection>().Where(c => c.MarketId == link.MarketId &&
                                  c.Status == ResolutionCorrectionStatus.Confirmed).OrderByDescending(c => c.RevisionNumber)
                                  .Select(c => c.EvidenceJson).FirstOrDefault(),
                              market.Slug,
                              market.Title,
                              Status = market.Status.ToString(),
                              market.ClosesAt,
                              market.ExpectedResolutionAt
                          }).ToListAsync(ct);

        var reviewed = releases.ToDictionary(r => r.Id, r => ReviewedEconomicActual.FromCorrection(
            links.FirstOrDefault(l => l.ReleaseId == r.Id && l.Review != null)?.Review, r.ActualValueRaw));

        var syncStates = await db.EconomicCalendarSyncStates.AsNoTracking()
            .Select(x => new { x.Provider, x.CompletedEpoch, x.LastRunAt, x.LastSuccessAt, x.Attempts, x.LastError })
            .ToListAsync(ct);

        return new
        {
            Sync = syncStates,
            Releases = releases.Select(release => new
            {
                release.Id,
                release.Provider,
                release.ExternalId,
                release.EventName,
                release.Country,
                release.Currency,
                release.EventType,
                release.Impact,
                release.PublishTime,
                release.ForecastValueRaw,
                release.ForecastValueNum,
                release.PreviousValueRaw,
                release.PreviousValueNum,
                ActualValueRaw = reviewed[release.Id]?.Raw ?? release.ActualValueRaw,
                ActualValueNum = reviewed[release.Id]?.Value ?? release.ActualValueNum,
                release.ObservedPreviousValueRaw,
                release.ObservedPreviousValueNum,
                release.Status,
                Result = reviewed[release.Id]?.Direction.ToString() ?? release.Result,
                release.EpsilonUsed,
                release.SkipReason,
                release.ProviderDriftNote,
                release.PredictionEventId,
                SourceUrl = reviewed[release.Id]?.SourceUrl ?? release.SourceUrl,
                VerificationSourceUrl = reviewed[release.Id] is null ? release.VerificationSourceUrl : null,
                release.MarketsCreatedAt,
                release.ActualObservedAt,
                release.ResolvedAt,
                release.Attempts,
                release.NextAttemptAt,
                release.LastError,
                release.CreatedAt,
                release.UpdatedAt,
                Markets = links.Where(link => link.ReleaseId == release.Id)
                    .OrderBy(link => link.Variant)
                    .Select(link => new
                    {
                        link.MarketId,
                        link.Variant,
                        link.Slug,
                        link.Title,
                        link.Status,
                        link.ClosesAt,
                        link.ExpectedResolutionAt,
                        link.ResolutionId
                    })
            })
        };
    }

    internal static async Task<object> LoadFootballOddsAsync(
        PredictionMarketDbContext db,
        FootballMatchStatus? statusFilter,
        int limit,
        CancellationToken ct,
        bool protocolQueue = false,
        int offset = 0,
        bool? awaitingConfirmation = null)
    {
        var query = db.FootballMatches.AsNoTracking();
        if (statusFilter.HasValue) query = query.Where(match => match.Status == statusFilter.Value);
        var unsigned = db.Set<FootballProtocol>().Where(p => p.SupersededAt == null && p.ConfirmedAt == null).Select(p => p.MatchId)
            .Union(db.Set<FootballProtocolRevision>().Where(p => p.SupersededAt == null && p.ConfirmedAt == null).Select(p => p.MatchId));
        if (protocolQueue)
        {
            query = query.Where(match => (match.Status == FootballMatchStatus.AwaitingScore ||
                match.Status == FootballMatchStatus.Stalled || unsigned.Contains(match.Id))
                && db.FootballMatchMarkets.Any(link => link.MatchId == match.Id));
            if (awaitingConfirmation.HasValue)
                query = query.Where(match => unsigned.Contains(match.Id) == awaitingConfirmation.Value);
        }
        var ordered = protocolQueue ? query.OrderBy(match => match.CommenceTime) : query.OrderByDescending(match => match.UpdatedAt);
        int? queueTotal = protocolQueue ? await query.CountAsync(ct) : null;
        var matches = await ordered.ThenBy(match => match.Id).Skip(offset).Take(limit).ToListAsync(ct);
        var matchIds = matches.Select(match => match.Id).ToArray();
        var pendingProposals = await unsigned.Where(id => matchIds.Contains(id)).ToListAsync(ct);
        var links = await (from link in db.FootballMatchMarkets.AsNoTracking()
                           join market in db.Markets.AsNoTracking() on link.MarketId equals market.Id
                           where matchIds.Contains(link.MatchId)
                           select new
                           {
                               link.MatchId,
                               link.MarketId,
                               Variant = link.Variant.ToString(),
                               market.Slug,
                               market.Title,
                               Status = market.Status.ToString(),
                               market.ClosesAt,
                               market.TradingClosesAt,
                               market.ExpectedResolutionAt,
                               link.ResolutionId
                           }).ToListAsync(ct);
        var leagues = await db.FootballLeagues.AsNoTracking()
            .OrderBy(league => league.SortOrder).ThenBy(league => league.SportKey).ToListAsync(ct);
        var sync = await db.FootballOddsSyncStates.AsNoTracking().ToListAsync(ct);
        var latestCredits = await db.FootballOddsApiRequestLogs.AsNoTracking()
            .OrderByDescending(log => log.Timestamp).Select(log => new
            {
                log.Timestamp,
                log.CreditsRemaining,
                log.CreditsUsedTotal,
                log.RequestType,
                log.Success
            }).FirstOrDefaultAsync(ct);
        return new
        {
            Leagues = leagues.Select(league => new
            {
                league.Id,
                league.SportKey,
                league.TitleEn,
                league.TitleRu,
                league.IsActive,
                league.SortOrder
            }),
            Sync = sync.Select(state => new
            {
                state.Provider,
                state.LastRunAt,
                state.LastSuccessAt,
                state.NextEligibleAt,
                state.LastCreditsRemaining,
                state.Attempts,
                LastError = FootballEvidenceRedaction.Text(state.LastError),
                state.UpdatedAt
            }),
            Credits = latestCredits,
            QueueTotal = queueTotal,
            Matches = matches.Select(match => new
            {
                AwaitingConfirmation = pendingProposals.Contains(match.Id),
                match.Id,
                match.Provider,
                match.ExternalEventId,
                match.Sport,
                match.SportKey,
                match.LeagueTitle,
                match.HomeTeam,
                match.AwayTeam,
                match.CommenceTime,
                Status = match.Status.ToString(),
                Result = match.Result == null ? null : match.Result.ToString(),
                match.HomeScore,
                match.AwayScore,
                ProbabilitySource = match.ProbabilitySource == null ? null : match.ProbabilitySource.ToString(),
                match.SkipReason,
                match.ProviderDriftNote,
                match.PredictionEventId,
                SourceUrl = FootballEvidenceRedaction.Text(match.SourceUrl),
                VerificationSourceUrl = FootballEvidenceRedaction.Text(match.VerificationSourceUrl),
                match.MarketsCreatedAt,
                match.ScoreObservedAt,
                match.ResolvedAt,
                match.Attempts,
                match.NextAttemptAt,
                LastError = FootballEvidenceRedaction.Text(match.LastError),
                match.CreatedAt,
                match.UpdatedAt,
                Markets = links.Where(link => link.MatchId == match.Id)
                    .OrderBy(link => link.Variant)
                    .Select(link => new
                    {
                        link.MarketId,
                        link.Variant,
                        link.Slug,
                        link.Title,
                        link.Status,
                        link.ClosesAt,
                        link.TradingClosesAt,
                        link.ExpectedResolutionAt,
                        link.ResolutionId
                    })
            })
        };
    }

    private static async Task<IResult> GetAuditAsync(
        PredictionMarketDbContext db,
        IConfiguration configuration,
        CancellationToken ct)
    {
        var maxAttempts = GetOutboxMaxAttempts(configuration);
        var messages = db.OutboxMessages.AsNoTracking();
        // Old APIs used the admin type for the customer's own uploads and support closures. Classify
        // them before applying limits so a busy customer cannot displace operator history.
        var clientIds = db.Database.IsNpgsql() ? db.Database.SqlQueryRaw<Guid>("""
            SELECT m."Id" AS "Value" FROM outbox_messages m WHERE m."Type"='client.operation'
            OR (m."Type"='admin.client-operation' AND m."PayloadJson"->>'actorKind' IS NULL
              AND m."PayloadJson"->>'action' IN ('document-upload','support-close') AND (
                NOT EXISTS (SELECT FROM admin_accounts a WHERE a."Id"::text=m."PayloadJson"->>'actorId')
                OR (m."PayloadJson"->>'action'='document-upload' AND EXISTS (SELECT FROM verification_documents d
                  WHERE d."Id"::text=m."PayloadJson"->>'entityId' AND d."UserId"::text=m."PayloadJson"->>'actorId' AND d."SubmittedByAdminId" IS NULL))
                OR (m."PayloadJson"->>'action'='support-close' AND EXISTS (SELECT FROM support_conversations c
                  WHERE c."Id"::text=m."PayloadJson"->>'entityId' AND c."UserId"::text=m."PayloadJson"->>'actorId'))))
            """) : messages.Where(x => x.Type == "client.operation").Select(x => x.Id);
        var rows = await messages.Where(x => x.Type.StartsWith("admin.") && !clientIds.Contains(x.Id))
            .OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.Sequence).Take(200).ToListAsync(ct);
        rows.AddRange(await messages.Where(x => !x.Type.StartsWith("admin.") && x.Type != "client.operation")
            .OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.Sequence).Take(100).ToListAsync(ct));
        var clientRows = await messages.Where(x => clientIds.Contains(x.Id))
            .OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.Sequence).Take(20).ToListAsync(ct);
        var customerActions = clientRows.Select(x => x.Id).ToHashSet();
        rows.AddRange(clientRows);
        return Results.Ok(rows.OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.Sequence).Select(row =>
        {
            var metadata = AdminActionAudit.ReadMetadata(row.PayloadJson);
            var deliveryResult = row.ProcessedAt.HasValue ? "success"
                : row.Attempts >= maxAttempts ? "dead_letter"
                : row.LastError is not null ? "retrying"
                : "pending";
            return new
            {
                row.Id,
                At = row.OccurredAt,
                Actor = metadata?.ActorId.ToString() ?? (row.Audience == OutboxAudience.System ? "worker" : "platform"),
                ActorType = customerActions.Contains(row.Id) ? "client" : metadata is not null ? "admin"
                    : row.Type.Contains("market-maker", StringComparison.OrdinalIgnoreCase) ? "mm" : "system",
                Action = metadata?.Action ?? row.Type,
                Entity = metadata?.EntityType ?? (row.MarketId.HasValue ? "market" : row.UserId.HasValue ? "user" : "system"),
                EntityId = metadata?.EntityId ?? (row.MarketId ?? row.UserId)?.ToString() ?? "platform",
                RequestId = row.Id.ToString("N"),
                Ip = "internal",
                Result = deliveryResult,
                Detail = metadata is not null
                    ? FootballEvidenceRedaction.Text($"{metadata.Reason} · {metadata.Before} → {metadata.After}")
                    : FootballEvidenceRedaction.Text(row.LastError) ?? Compact(FootballEvidenceRedaction.Json(row.PayloadJson), 280)
            };
        }));
    }

    internal enum AdminEventType
    {
        Hourly,
        Forex,
        Economic,
        Natural,
        Football,
        Manual
    }

    /// <summary>
    /// Accepts the catalog family token, <c>all</c>, or an omitted value. Unknown tokens fail closed so a typo cannot
    /// silently return the unfiltered hourly-heavy snapshot.
    /// </summary>
    internal static bool TryParseAdminEventType(string? type, out AdminEventType? parsed)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            parsed = null;
            return true;
        }

        var token = type.Trim();
        if (token.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            parsed = null;
            return true;
        }
        if (Enum.TryParse<AdminEventType>(token, ignoreCase: true, out var value) &&
            Enum.IsDefined(value) &&
            !int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            parsed = value;
            return true;
        }

        parsed = null;
        return false;
    }

    internal static async Task<List<object>> LoadEventsAsync(
        PredictionMarketDbContext db,
        CancellationToken ct,
        Guid? onlyId = null,
        AdminEventType? type = null)
    {
        var eventsQuery = from predictionEvent in db.Events.AsNoTracking()
                          join category in db.Categories.AsNoTracking() on predictionEvent.CategoryId equals category.Id
                          select new { predictionEvent, category };
        if (onlyId.HasValue) eventsQuery = eventsQuery.Where(row => row.predictionEvent.Id == onlyId.Value);
        // Family filter is applied before the newest-200 cap so a finished natural or economic event is still
        // reachable after days of hourly windows.
        eventsQuery = type switch
        {
            AdminEventType.Hourly => eventsQuery.Where(row =>
                db.Markets.Any(market => market.EventId == row.predictionEvent.Id &&
                    market.Template == MarketTemplate.PriceDirection && market.SourceInterval == "1h")),
            AdminEventType.Forex => eventsQuery.Where(row =>
                db.Markets.Any(market => market.EventId == row.predictionEvent.Id &&
                    market.Template == MarketTemplate.PriceDirection && market.SourceInterval != "1h")),
            AdminEventType.Economic => eventsQuery.Where(row =>
                db.Markets.Any(market => market.EventId == row.predictionEvent.Id &&
                    market.Template == MarketTemplate.EconomicRelease)),
            AdminEventType.Natural => eventsQuery.Where(row =>
                db.Markets.Any(market => market.EventId == row.predictionEvent.Id &&
                    (market.Template == MarketTemplate.NaturalEarthquake ||
                     market.Template == MarketTemplate.NaturalWeather))),
            AdminEventType.Football => eventsQuery.Where(row =>
                db.Markets.Any(market => market.EventId == row.predictionEvent.Id &&
                    market.Template == MarketTemplate.FootballMatch)),
            AdminEventType.Manual => eventsQuery.Where(row =>
                db.Markets.Any(market => market.EventId == row.predictionEvent.Id &&
                    (market.Template == MarketTemplate.ManualBinary ||
                     market.Template == MarketTemplate.MutuallyExclusive))),
            _ => eventsQuery
        };
        var rows = await eventsQuery.OrderByDescending(row => row.predictionEvent.CreatedAt).Take(200).ToListAsync(ct);
        var ids = rows.Select(x => x.predictionEvent.Id).ToArray();
        var markets = await db.Markets.AsNoTracking().Where(x => ids.Contains(x.EventId)).ToListAsync(ct);
        var marketIds = markets.Select(x => x.Id).ToArray();
        var fillStats = await db.Fills.AsNoTracking().Where(x => marketIds.Contains(x.MarketId)).GroupBy(x => x.MarketId)
            .Select(x => new { MarketId = x.Key, Count = x.Count(), Volume = x.Sum(y => y.GrossAtoms) })
            .ToDictionaryAsync(x => x.MarketId, ct);
        var openOrders = await db.Orders.AsNoTracking().Where(x => marketIds.Contains(x.MarketId) &&
                (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
            .GroupBy(x => x.MarketId).Select(x => new { MarketId = x.Key, Count = x.Count() })
            .ToDictionaryAsync(x => x.MarketId, x => x.Count, ct);
        var participantPairs = await (from order in db.Orders.AsNoTracking()
                                      join account in db.WalletAccounts.AsNoTracking() on order.AccountId equals account.Id
                                      where marketIds.Contains(order.MarketId) &&
                                            order.Status != OrderStatus.Rejected &&
                                            account.OwnerUserId.HasValue
                                      select new { order.MarketId, UserId = account.OwnerUserId!.Value })
            .Distinct().ToListAsync(ct);
        var participantCounts = participantPairs.GroupBy(x => x.MarketId)
            .ToDictionary(x => x.Key, x => x.Select(y => y.UserId).Distinct().Count());
        var makerTraderPairs = await (from fill in db.Fills.AsNoTracking()
                                      join order in db.Orders.AsNoTracking() on fill.MakerOrderId equals order.Id
                                      join account in db.WalletAccounts.AsNoTracking() on order.AccountId equals account.Id
                                      where marketIds.Contains(fill.MarketId) && account.OwnerUserId.HasValue
                                      select new { fill.MarketId, UserId = account.OwnerUserId!.Value })
            .Distinct().ToListAsync(ct);
        var takerTraderPairs = await (from fill in db.Fills.AsNoTracking()
                                      join order in db.Orders.AsNoTracking() on fill.TakerOrderId equals order.Id
                                      join account in db.WalletAccounts.AsNoTracking() on order.AccountId equals account.Id
                                      where marketIds.Contains(fill.MarketId) && account.OwnerUserId.HasValue
                                      select new { fill.MarketId, UserId = account.OwnerUserId!.Value })
            .Distinct().ToListAsync(ct);
        var traderCounts = makerTraderPairs.Concat(takerTraderPairs).Distinct().GroupBy(x => x.MarketId)
            .ToDictionary(x => x.Key, x => x.Select(y => y.UserId).Distinct().Count());
        return rows.Select(row =>
        {
            var eventMarkets = markets.Where(x => x.EventId == row.predictionEvent.Id).ToArray();
            var orderedEventMarkets = eventMarkets
                .OrderBy(x => EventMarketSortBucket(x.Status))
                .ThenBy(x => EventMarketSortBucket(x.Status) <= 1 ? x.ClosesAt.UtcTicks : -x.ClosesAt.UtcTicks)
                .ThenBy(x => x.Id)
                .ToArray();
            var live = eventMarkets.Count(x => x.Status is MarketStatus.Open or MarketStatus.Suspended or MarketStatus.Closing);
            var status = eventMarkets.Length == 0 || eventMarkets.All(x => x.Status == MarketStatus.Draft) ? "draft"
                : live > 0 ? "live"
                : eventMarkets.Any(x => x.Status is MarketStatus.Draft or MarketStatus.Scheduled) ? "scheduled"
                : "finished";
            var eventVolume = eventMarkets.Sum(x => fillStats.GetValueOrDefault(x.Id)?.Volume ?? 0);
            return (object)new
            {
                row.predictionEvent.Id,
                row.predictionEvent.Slug,
                row.predictionEvent.Title,
                Grouping = row.predictionEvent.Grouping.ToString(),
                row.predictionEvent.SeriesKey,
                Category = row.category.Title,
                CategorySlug = row.category.Slug,
                Status = status,
                MarketsCount = eventMarkets.Length,
                LiveMarketsCount = live,
                VolumeAtoms = eventVolume,
                VolumeVusd = MarketConstants.AtomsToVusd(eventVolume),
                StartsAt = row.predictionEvent.StartsAt ?? row.predictionEvent.CreatedAt,
                Owner = "Система",
                Markets = orderedEventMarkets.Select(market => new
                {
                    market.Id,
                    market.Title,
                    Template = market.Template.ToString(),
                    market.SourceProvider,
                    market.SourceSymbol,
                    market.SourceInterval,
                    market.StrikePrice,
                    Status = MarketStatusName(market.Status),
                    market.OpensAt,
                    market.ClosesAt,
                    market.TradingClosesAt,
                    OpenOrders = openOrders.GetValueOrDefault(market.Id),
                    UniqueParticipants = participantCounts.GetValueOrDefault(market.Id),
                    FillCount = fillStats.GetValueOrDefault(market.Id)?.Count ?? 0,
                    TraderCount = traderCounts.GetValueOrDefault(market.Id),
                    VolumeAtoms = fillStats.GetValueOrDefault(market.Id)?.Volume ?? 0,
                    VolumeVusd = MarketConstants.AtomsToVusd(fillStats.GetValueOrDefault(market.Id)?.Volume ?? 0)
                })
            };
        }).ToList();
    }

    private static async Task<List<object>> LoadMarketSummariesAsync(PredictionMarketDbContext db, int take, CancellationToken ct, Guid? onlyId = null)
    {
        var query = from market in db.Markets.AsNoTracking()
                    join predictionEvent in db.Events.AsNoTracking() on market.EventId equals predictionEvent.Id
                    join category in db.Categories.AsNoTracking() on predictionEvent.CategoryId equals category.Id
                    select new { market, predictionEvent, category };
        if (onlyId.HasValue) query = query.Where(x => x.market.Id == onlyId.Value);
        else query = query.Where(x => x.market.Status == MarketStatus.Open || x.market.Status == MarketStatus.Suspended ||
                                      x.market.Status == MarketStatus.Closing || x.market.Status == MarketStatus.Closed)
                .OrderBy(x => x.market.ClosesAt);
        var rows = await query.Take(take).ToListAsync(ct);
        var ids = rows.Select(x => x.market.Id).ToArray();
        var outcomes = await db.Outcomes.AsNoTracking().Where(x => ids.Contains(x.MarketId)).OrderBy(x => x.SortOrder).ToListAsync(ct);
        var fills = await db.Fills.AsNoTracking().Where(x => ids.Contains(x.MarketId)).ToListAsync(ct);
        var openOrders = await db.Orders.AsNoTracking().Where(x => ids.Contains(x.MarketId) &&
                (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
            .GroupBy(x => x.MarketId).Select(x => new { MarketId = x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.MarketId, x => x.Count, ct);
        return rows.Select(row =>
        {
            var marketOutcomes = outcomes.Where(x => x.MarketId == row.market.Id).ToArray();
            decimal Price(Guid outcomeId, int initialProbabilityBps)
            {
                var last = fills.Where(x => x.OutcomeId == outcomeId).OrderByDescending(x => x.CreatedAt).FirstOrDefault();
                return (last?.PriceAtoms ?? initialProbabilityBps) / 100m;
            }
            var outcomePrices = marketOutcomes.Select(outcome => new
            {
                OutcomeId = outcome.Id, outcome.Slug, outcome.Title, outcome.SortOrder,
                Price = Price(outcome.Id, outcome.InitialProbabilityBps)
            }).ToArray();
            return (object)new
            {
                row.market.Id,
                EventId = row.predictionEvent.Id,
                EventSlug = row.predictionEvent.Slug,
                EventTitle = row.predictionEvent.Title,
                row.market.Title,
                Category = row.category.Title,
                CategorySlug = row.category.Slug,
                Template = row.market.Template.ToString(),
                row.market.SourceProvider,
                row.market.SourceSymbol,
                row.market.SourceInterval,
                row.market.StrikePrice,
                Status = MarketStatusName(row.market.Status),
                Outcomes = outcomePrices,
                // Compatibility aliases for binary dashboard cards.
                YesPrice = outcomePrices.ElementAtOrDefault(0)?.Price ?? 0,
                NoPrice = outcomePrices.ElementAtOrDefault(1)?.Price ?? 0,
                VolumeAtoms = fills.Where(x => x.MarketId == row.market.Id).Sum(x => x.GrossAtoms),
                VolumeVusd = MarketConstants.AtomsToVusd(fills.Where(x => x.MarketId == row.market.Id).Sum(x => x.GrossAtoms)),
                OpenOrders = openOrders.GetValueOrDefault(row.market.Id),
                CloseAt = row.market.ClosesAt,
                TradingClosesAt = row.market.TradingClosesAt,
                Risk = row.market.Status is MarketStatus.Suspended or MarketStatus.Closing or MarketStatus.Closed ? "warning" : "positive"
            };
        }).ToList();
    }

    internal static IQueryable<Domain.Catalog.Market> ManualResolutionMarkets(PredictionMarketDbContext db, DateTimeOffset now) =>
        db.Markets.AsNoTracking().Where(market => market.Status == MarketStatus.Closed &&
            !db.EconomicReleaseMarkets.Any(link => link.MarketId == market.Id) &&
            !db.NaturalEarthquakeMarkets.Any(link => link.MarketId == market.Id) &&
            !db.NaturalWeatherMarkets.Any(link => link.MarketId == market.Id) &&
            !db.FootballMatchMarkets.Any(link => link.MarketId == market.Id) &&
            (market.ExpectedResolutionAt.HasValue ? market.ExpectedResolutionAt.Value <= now :
                market.Template != MarketTemplate.PriceDirection || market.ClosesAt <= now));

    internal static async Task<List<object>> LoadResolutionCandidatesAsync(
        PredictionMarketDbContext db,
        DateTimeOffset now,
        int take,
        CancellationToken ct)
    {
        var markets = await (from market in ManualResolutionMarkets(db, now)
                             join predictionEvent in db.Events.AsNoTracking() on market.EventId equals predictionEvent.Id
                             orderby market.ClosesAt, market.Id
                             select new { market, predictionEvent }).Take(take).ToListAsync(ct);
        var ids = markets.Select(x => x.market.Id).ToArray();
        var rejected = await db.Set<RejectedManualResolution>().AsNoTracking().Where(x => ids.Contains(x.MarketId))
            .GroupBy(x => x.MarketId).Select(g => g.OrderByDescending(x => x.Revision)
                .Select(x => new { x.Id, x.MarketId, x.Revision, x.Reason, x.RejectedAt }).First())
            .ToDictionaryAsync(x => x.MarketId, ct);
        var outcomes = await db.Outcomes.AsNoTracking().Where(x => ids.Contains(x.MarketId)).OrderBy(x => x.SortOrder).ToListAsync(ct);
        var resolutions = await db.MarketResolutions.AsNoTracking().Include(x => x.Payouts).Where(x => ids.Contains(x.MarketId)).ToListAsync(ct);
        var collateral = await db.MarketCollaterals.AsNoTracking().Where(x => ids.Contains(x.MarketId)).ToDictionaryAsync(x => x.MarketId, ct);
        var outcomeIds = outcomes.Select(x => x.Id).ToArray();
        var holders = await db.Positions.AsNoTracking().Where(x => outcomeIds.Contains(x.OutcomeId) && x.Quantity > 0)
            .Join(db.Outcomes.AsNoTracking(), position => position.OutcomeId, outcome => outcome.Id, (position, outcome) => new { position.AccountId, outcome.MarketId })
            .GroupBy(x => x.MarketId).Select(x => new { MarketId = x.Key, Count = x.Select(y => y.AccountId).Distinct().Count() })
            .ToDictionaryAsync(x => x.MarketId, x => x.Count, ct);
        return markets.Select(row =>
        {
            var marketOutcomes = outcomes.Where(x => x.MarketId == row.market.Id).OrderBy(x => x.SortOrder).ToArray();
            var resolution = resolutions.SingleOrDefault(x => x.MarketId == row.market.Id);
            var winning = resolution?.WinningOutcomeId is Guid winningId ? marketOutcomes.SingleOrDefault(x => x.Id == winningId) : null;
            var proposed = resolution?.Method == ResolutionMethod.Void ? "CANCEL"
                : winning is null ? "CANCEL" : winning.Slug.ToUpperInvariant();
            var evidence = FootballEvidenceRedaction.Json(resolution?.EvidenceJson ?? "{}");
            using var parsed = JsonDocument.Parse(evidence);
            string? EvidenceText(string name) => parsed.RootElement.ValueKind == JsonValueKind.Object &&
                parsed.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var sourceTime = parsed.RootElement.ValueKind == JsonValueKind.Object &&
                parsed.RootElement.TryGetProperty("sourceTimestamp", out var timestamp) && timestamp.ValueKind == JsonValueKind.String &&
                timestamp.TryGetDateTimeOffset(out var recorded) ? recorded.ToUniversalTime() : resolution?.ProposedAt ?? row.market.ClosesAt;
            var lastRejection = rejected.GetValueOrDefault(row.market.Id);
            return (object)new
            {
                Id = (resolution?.Id ?? row.market.Id).ToString(),
                MarketId = row.market.Id.ToString(),
                EventTitle = row.predictionEvent.Title,
                MarketTitle = row.market.Title,
                Template = row.market.Template.ToString(),
                row.market.SourceProvider,
                row.market.SourceSymbol,
                row.market.SourceInterval,
                row.market.StrikePrice,
                Rules = row.market.Rules,
                Outcomes = marketOutcomes.Select(outcome => new { outcome.Id, outcome.Slug, outcome.Title, outcome.SortOrder }),
                ProposedByAdminId = resolution?.ProposedByUserId,
                ProposalRevision = (lastRejection?.Revision ?? 0) + 1,
                LastRejection = lastRejection,
                EvidenceJson = resolution is null ? null : evidence,
                ProposedWinningOutcomeId = resolution?.WinningOutcomeId,
                ProposedPayouts = resolution?.Payouts.OrderBy(payout => marketOutcomes.Single(outcome => outcome.Id == payout.OutcomeId).SortOrder)
                    .Select(payout => new { payout.OutcomeId, payout.PayoutAtoms }).ToArray() ?? [],
                ProposedOutcome = proposed,
                SourceName = EvidenceText("sourceName") ?? resolution?.Method.ToString() ?? "Ожидает preview",
                SourceUrl = FootballEvidenceRedaction.Text(resolution?.SourceUrl) ?? string.Empty,
                SourceTimestamp = sourceTime,
                EvidenceHash = Hash(resolution?.EvidenceJson ?? "{}"),
                ProposedBy = resolution is null ? "Не назначен" : "Администратор",
                ProposedAt = resolution?.ProposedAt ?? row.market.ClosesAt,
                ExposureAtoms = collateral.GetValueOrDefault(row.market.Id)?.LockedAtoms ?? 0,
                ExposureVusd = MarketConstants.AtomsToVusd(collateral.GetValueOrDefault(row.market.Id)?.LockedAtoms ?? 0),
                HoldersCount = holders.GetValueOrDefault(row.market.Id),
                PayoutAtoms = collateral.GetValueOrDefault(row.market.Id)?.LockedAtoms ?? 0,
                PayoutVusd = MarketConstants.AtomsToVusd(collateral.GetValueOrDefault(row.market.Id)?.LockedAtoms ?? 0),
                Note = resolution is null ? "Выберите исход, добавьте evidence и выполните preview перед подтверждением." : EvidenceText("note") ?? evidence,
                Checklist = new[]
                {
                    new { Label = "Рынок закрыт для торговли", Passed = true },
                    new { Label = "Источник результата указан", Passed = resolution is not null && (!string.IsNullOrWhiteSpace(resolution.SourceUrl) || !string.IsNullOrWhiteSpace(resolution.EvidenceJson)) },
                    new { Label = "Evidence сохранён", Passed = resolution is not null },
                    new { Label = "Открытые заявки будут сняты settlement worker", Passed = true }
                }
            };
        }).ToList();
    }

    internal static async Task<List<object>> LoadJobsAsync(
        PredictionMarketDbContext db,
        DateTimeOffset now,
        IConfiguration configuration,
        CancellationToken ct)
    {
        var maxAttempts = GetOutboxMaxAttempts(configuration);
        var outboxPending = await db.OutboxMessages.CountAsync(
            x => x.ProcessedAt == null && x.Attempts < maxAttempts, ct);
        var outboxRetrying = await db.OutboxMessages.CountAsync(
            x => x.ProcessedAt == null && x.Attempts > 0 && x.Attempts < maxAttempts, ct);
        var outboxDeadLetters = await db.OutboxMessages.CountAsync(
            x => x.ProcessedAt == null && x.Attempts >= maxAttempts, ct);
        var settlement = await db.Markets.CountAsync(x => x.Status == MarketStatus.Resolving || x.Status == MarketStatus.Settling, ct);
        var mmRuntime = MarketMakerRuntimeOptions.Read(configuration);
        var mmMarkets = await (from config in db.MarketMakerConfigs.AsNoTracking()
                               join market in db.Markets on config.MarketId equals market.Id
                               join state in db.MarketMakerStates on config.MarketId equals state.MarketId into states
                               from state in states.DefaultIfEmpty()
                               where config.Enabled && market.Status == MarketStatus.Open && market.OpensAt <= now &&
                                   (market.TradingClosesAt ?? market.ClosesAt) > now && market.TradingEndedAt == null
                               select new { config.KillSwitch, LastRefreshAt = state == null ? (DateTimeOffset?)null : state.LastRefreshAt,
                                   Errors = state == null ? 0 : state.ConsecutiveErrors }).ToArrayAsync(ct);
        var mmErrors = mmMarkets.Sum(x => x.Errors);
        var lastMm = mmMarkets.Length == 0 || mmMarkets.Any(x => x.LastRefreshAt == null)
            ? null : mmMarkets.Min(x => x.LastRefreshAt);
        var mmStatus = !mmRuntime.Enabled ? "disabled" : mmMarkets.Length == 0 ? "idle"
            : mmErrors > 0 || mmMarkets.Any(x => x.KillSwitch) ? "error"
            : mmMarkets.Any(x => !MarketMakerQuoteSafety.HasFreshHeartbeat(x.LastRefreshAt, now, mmRuntime.RefreshSeconds)) ? "stale" : "healthy";
        var hourlyPending = await db.HourlyMarketJobs.CountAsync(x => x.Status != HourlyMarketJobStatus.Completed, ct);
        var hourlyErrors = await db.HourlyMarketJobs.CountAsync(x => x.LastError != null, ct);
        var lastHourly = await db.HourlyMarketJobs.MaxAsync(x => (DateTimeOffset?)x.UpdatedAt, ct);
        var calendarPending = await db.EconomicReleases.CountAsync(
            x => x.PredictionEventId != null && x.Status != EconomicReleaseStatus.Resolved, ct);
        var calendarStalled = await db.EconomicReleases.CountAsync(x => x.Status == EconomicReleaseStatus.Stalled, ct);
        var lastCalendar = await db.EconomicReleases.MaxAsync(x => (DateTimeOffset?)x.UpdatedAt, ct);
        var calendarEnabled = configuration.GetValue("EconomicCalendar:Enabled", false);
        var calendarMode = configuration["EconomicCalendar:Mode"]?.Trim() ?? "ForexFactory";
        var calendarProvider = calendarMode.Equals("Mock", StringComparison.OrdinalIgnoreCase)
            ? "mock"
            : "forexfactory";
        var calendarSync = await db.EconomicCalendarSyncStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Provider == calendarProvider, ct);
        var calendarSyncWarning = calendarSync is null ||
                                  !calendarSync.IsEpochComplete(EconomicCalendarSyncSchedule.CurrentEpoch(now)) ||
                                  calendarSync.Attempts > 0 ||
                                  !string.IsNullOrWhiteSpace(calendarSync.LastError);
        var calendarStatus = !calendarEnabled
            ? "paused"
            : calendarSyncWarning || calendarStalled > 0 ? "warning" : "healthy";
        var calendarFailures = calendarStalled + (calendarSync?.Attempts ?? 0);
        var quotes = await LoadReferenceSubscriptionAlertAsync(db, configuration, now, ct);
        var earthquakeEnabled = configuration.GetValue("NaturalEarthquake:Enabled", false);
        var earthquakePending = await db.NaturalEarthquakeOccurrences.CountAsync(
            x => x.Status != NaturalOccurrenceStatus.Resolved, ct);
        var earthquakeStalled = await db.NaturalEarthquakeOccurrences.CountAsync(
            x => x.Status == NaturalOccurrenceStatus.Stalled, ct);
        var earthquakeIngestionErrors = await db.NaturalEarthquakeIngestions.CountAsync(x => x.LastError != null, ct);
        var lastEarthquake = await db.NaturalEarthquakeOccurrences.MaxAsync(x => (DateTimeOffset?)x.UpdatedAt, ct)
            ?? await db.NaturalEarthquakeIngestions.MaxAsync(x => (DateTimeOffset?)x.UpdatedAt, ct);
        var weatherEnabled = configuration.GetValue("NaturalWeather:Enabled", false);
        var weatherPending = await db.NaturalWeatherOccurrences.CountAsync(
            x => x.Status != NaturalOccurrenceStatus.Resolved, ct);
        var weatherStalled = await db.NaturalWeatherOccurrences.CountAsync(
            x => x.Status == NaturalOccurrenceStatus.Stalled, ct);
        // A fallback probability is a published market that carries no ensemble evidence, so it belongs on the
        // operator dashboard even though nothing failed afterwards.
        var weatherFallbacks = await db.NaturalWeatherOccurrences.CountAsync(
            x => x.ProbabilitySource == NaturalProbabilitySource.Fallback, ct);
        var lastWeather = await db.NaturalWeatherOccurrences.MaxAsync(x => (DateTimeOffset?)x.UpdatedAt, ct);
        var footballEnabled = configuration.GetValue("FootballOdds:Enabled", false);
        var footballPending = await db.FootballMatches.CountAsync(
            x => x.PredictionEventId != null && x.Status != FootballMatchStatus.Resolved, ct);
        var footballStalled = await db.FootballMatches.CountAsync(x => x.Status == FootballMatchStatus.Stalled, ct);
        var lastFootball = await db.FootballMatches.MaxAsync(x => (DateTimeOffset?)x.UpdatedAt, ct);
        var footballMode = configuration["FootballOdds:Mode"]?.Trim() ?? "OddsApi";
        var footballProvider = footballMode.Equals("Mock", StringComparison.OrdinalIgnoreCase) ? "mock" : "oddsapi";
        var footballSync = await db.FootballOddsSyncStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Provider == footballProvider, ct);
        var footballSyncWarning = footballSync is not null &&
                                  (footballSync.Attempts > 0 || !string.IsNullOrWhiteSpace(footballSync.LastError));
        var footballStatus = !footballEnabled
            ? "paused"
            : footballSyncWarning || footballStalled > 0 ? "warning" : "healthy";
        return
        [
            Job("realtime-outbox", "Доставка realtime событий", "Outbox",
                outboxDeadLetters > 0 ? "failed" : outboxRetrying > 0 ? "warning" : "healthy",
                "250 мс", now, now.AddMilliseconds(250), outboxPending, outboxDeadLetters),
            Job("market-maker", "Системная ликвидность", "Matching", mmStatus, $"{mmRuntime.RefreshSeconds} s", lastMm,
                mmRuntime.Enabled && mmMarkets.Length > 0 ? lastMm?.AddSeconds(mmRuntime.RefreshSeconds) : null, mmMarkets.Length, mmErrors),
            Job("settlement", "Пакетный расчёт позиций", "Settlement", "healthy", "каждые 2 сек", now, now.AddSeconds(2), settlement, 0),
            Job("hourly-markets", "BTC/ETH: создание и разрешение", "Lifecycle", hourlyErrors > 0 ? "warning" : "healthy",
                "worker cycle", lastHourly ?? now, now.AddSeconds(10), hourlyPending, hourlyErrors),
            Job("economic-calendar", "Экономический календарь: создание и разрешение", "Lifecycle",
                calendarStatus, "worker cycle", calendarSync?.UpdatedAt ?? lastCalendar ?? now, now.AddSeconds(60),
                calendarPending, calendarFailures),
            Job("natural-earthquake", "Землетрясения: каталог, создание и разрешение", "Lifecycle",
                !earthquakeEnabled ? "paused" : earthquakeStalled > 0 || earthquakeIngestionErrors > 0 ? "warning" : "healthy",
                "worker cycle", lastEarthquake ?? now, now.AddSeconds(60), earthquakePending,
                earthquakeStalled + earthquakeIngestionErrors),
            Job("natural-weather", "Температура: создание и расчёт", "Lifecycle",
                !weatherEnabled ? "paused" : weatherStalled > 0 ? "warning" : weatherFallbacks > 0 ? "warning" : "healthy",
                "worker cycle", lastWeather ?? now, now.AddSeconds(60), weatherPending, weatherStalled + weatherFallbacks),
            Job("football-odds", "Футбол: ближайшие матчи и разрешение счёта", "Lifecycle",
                footballStatus, "каждые 6 часов / monitor cycle", footballSync?.UpdatedAt ?? lastFootball ?? now,
                now.AddHours(6), footballPending, footballStalled + (footballSync?.Attempts ?? 0)),
            Job("reference-quotes", "Котировки Twelve Data: поток и запасной REST", "Lifecycle", quotes.Status,
                "worker session", quotes.LastRunAt ?? now, now.AddSeconds(60), quotes.ActiveCount, quotes.FallbackCount)
        ];
    }

    /// <summary>
    /// Reads the Worker's mirrored subscription state. A provider that cannot stream a symbol degrades it to REST
    /// rather than stopping the platform, so the condition has to reach an operator through the admin surface.
    /// </summary>
    internal static async Task<ReferenceSubscriptionAlert> LoadReferenceSubscriptionAlertAsync(
        PredictionMarketDbContext db,
        IConfiguration configuration,
        DateTimeOffset now,
        CancellationToken ct)
    {
        // The API deliberately does not receive the Worker's Forex flag because that flag also makes the
        // infrastructure layer require the provider secret at API startup. Compose supplies this non-secret mirror
        // so the admin surface can still report the Worker's persisted subscription health.
        var enabled = configuration.GetValue<bool?>("ReferenceQuotes:Enabled") ??
                      configuration.GetValue("ForexAutomation:Enabled", false);
        if (!enabled)
            return new ReferenceSubscriptionAlert("healthy", 0, 0, null, null);

        var health = await db.ReferenceSubscriptionHealth.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Provider == ReferenceSubscriptionProviders.TwelveData, ct);
        if (health is null)
            return new ReferenceSubscriptionAlert("warning", 0, 0, null,
                "Воркер ещё не сообщил о подписке на котировки.");

        var active = health.ReadActiveSymbols();
        var fallback = health.ReadFallbackSymbols();
        var observedAt = now.ToUniversalTime();
        if (health.Connected && observedAt - health.UpdatedAt > ReferenceSubscriptionLease)
            return new ReferenceSubscriptionAlert("failed", 0, active.Count + fallback.Count, health.UpdatedAt,
                "Воркер котировок перестал обновлять состояние подписки; последнее известное состояние устарело.");
        if (!health.Connected)
            return new ReferenceSubscriptionAlert("failed", 0, fallback.Count, health.UpdatedAt,
                health.LastFailureReason ?? "Сессия котировок не активна: цены берутся только из REST.");
        if (fallback.Count > 0)
            return new ReferenceSubscriptionAlert("warning", active.Count, fallback.Count, health.UpdatedAt,
                $"Провайдер не отдаёт поток по символам: {string.Join(", ", fallback)}. Эти котировки берутся из REST.");
        return new ReferenceSubscriptionAlert("healthy", active.Count, 0, health.UpdatedAt, null);
    }

    internal sealed record ReferenceSubscriptionAlert(
        string Status,
        int ActiveCount,
        int FallbackCount,
        DateTimeOffset? LastRunAt,
        string? Detail);

    private static object Metric(string label, string value, string delta, string detail, int[] points) =>
        new { Label = label, Value = value, Delta = delta, Tone = "info", Detail = detail, Points = points };

    private static object Queue(string id, string title, string description, int count, string sla, string tone, string href) =>
        new { Id = id, Title = title, Description = description, Count = count, Sla = sla, Tone = tone, Href = href };

    private static object Job(string id, string name, string group, string status, string cadence, DateTimeOffset? last,
        DateTimeOffset? next, int processed, int failed) => new
        {
            Id = id, Name = name, Group = group, Status = status, Cadence = cadence, LastRunAt = last,
            DurationMs = 0, NextRunAt = next, Processed = processed, Failed = failed
        };

    private static int GetOutboxMaxAttempts(IConfiguration configuration) =>
        Math.Clamp(configuration.GetValue("Realtime:OutboxMaxAttempts", 5), 1, 100);

    private static List<BookLevelRow> Levels(IEnumerable<(int Price, long Quantity)> source, bool descending)
    {
        var grouped = source.GroupBy(x => x.Price).Select(group => new { Price = group.Key / 100m, Quantity = group.Sum(x => x.Quantity) });
        var sorted = descending ? grouped.OrderByDescending(x => x.Price) : grouped.OrderBy(x => x.Price);
        decimal total = 0;
        return sorted.Take(20).Select(level =>
        {
            total += level.Quantity;
            return new BookLevelRow(level.Price, level.Quantity, total);
        }).ToList();
    }

    private static string MarketStatusName(MarketStatus status) => status switch
    {
        MarketStatus.Draft => "draft",
        MarketStatus.Scheduled => "scheduled",
        MarketStatus.Open => "open",
        MarketStatus.Suspended => "suspended",
        MarketStatus.Closing => "closing",
        MarketStatus.Closed or MarketStatus.Resolving => "resolution_pending",
        MarketStatus.Settling => "settling",
        MarketStatus.Settled => "settled",
        MarketStatus.Cancelled => "cancelled",
        _ => "draft"
    };

    private static int EventMarketSortBucket(MarketStatus status) => status switch
    {
        MarketStatus.Open or MarketStatus.Suspended or MarketStatus.Closing => 0,
        MarketStatus.Draft or MarketStatus.Scheduled => 1,
        _ => 2
    };

    private static string FormatVusd(long atoms) => $"{MarketConstants.AtomsToVusd(atoms):N2} VUSD";

    private static string Initials(string value) => string.Concat(value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Take(2).Select(x => char.ToUpperInvariant(x[0])));

    private static string Hash(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes).ToLowerInvariant()[..16];
    }

    private static string Compact(string value, int max)
    {
        var compact = value.ReplaceLineEndings(" ").Trim();
        return compact.Length <= max ? compact : $"{compact[..max]}…";
    }

    private sealed record BookLevelRow(decimal Price, long Quantity, decimal Total);
    private sealed record AdminUserIdentityRow(Guid Id, string DisplayName, string Handle, string Email);
    private sealed record AdminActorRow(Guid AccountId, string AccountKind, string AccountName, AdminUserIdentityRow? User);
}
