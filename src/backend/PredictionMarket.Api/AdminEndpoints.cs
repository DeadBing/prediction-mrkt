using System.Data;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;
using System.Text.Json;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Api;

public static partial class AdminEndpoints
{
    internal static async Task<IResult> GetMarketMakerAsync(Guid id, HttpContext context,
        PredictionMarketDbContext db, IConfiguration configuration, TimeProvider clock, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct) : null;
        var config = await db.MarketMakerConfigs.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == id, ct);
        if (config is null) return Results.NotFound();
        var state = await db.MarketMakerStates.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == id, ct);
        var market = await db.Markets.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        var activeQuotes = await db.Orders.CountAsync(x => x.MarketId == id && x.Source == OrderSource.MarketMaker &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled), ct);
        var reservedQuoteAtoms = await db.Orders.Where(x => x.MarketId == id && x.Source == OrderSource.MarketMaker &&
            x.Side == OrderSide.Buy && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
            .SumAsync(x => (long?)x.LimitPriceAtoms * (x.Quantity - x.FilledQuantity), ct) ?? 0;
        var inventories = await db.Outcomes.AsNoTracking().Where(x => x.MarketId == id).OrderBy(x => x.SortOrder)
            .Select(outcome => new
            {
                OutcomeId = outcome.Id, outcome.Title, outcome.SortOrder,
                Quantity = db.Positions.Where(position => position.OutcomeId == outcome.Id && position.AccountId == config.SystemAccountId)
                    .Select(position => (long?)position.Quantity).FirstOrDefault() ?? 0,
                ReservedQuantity = db.Positions.Where(position => position.OutcomeId == outcome.Id && position.AccountId == config.SystemAccountId)
                    .Select(position => (long?)position.ReservedQuantity).FirstOrDefault() ?? 0
            }).ToArrayAsync(ct);
        var runtime = MarketMakerRuntimeOptions.Read(configuration);
        var fairValue = await MarketMakerQuoteSafety.ReadAsync(db, id, ct);
        var now = clock.GetUtcNow();
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Results.Ok(new
        {
            Config = config, State = state, RuntimeEnabled = runtime.Enabled, runtime.RefreshSeconds,
            ActiveQuotes = activeQuotes, ReservedQuoteAtoms = reservedQuoteAtoms, Inventories = inventories,
            AcceptsOrders = market.AcceptsOrdersAt(now), ObservedAt = now,
            FairValueValidUntil = fairValue?.ValidUntil
        });
    }

    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Market, resolution, safety, market-making and automation commands are platform operations (ADR 0004).
        var platform = endpoints.MapGroup("/api/admin").WithTags("Admin").RequireAuthorization(AuthPolicies.Admin);
        var admin = platform.MapGroup("").RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.PlatformMarkets);
        var operations = platform.MapGroup("").RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.PlatformOperations);
        var mm = platform.MapGroup("").RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.PlatformMarketMaking);

        admin.MapGet("/markets/{id:guid}/group-review", async (Guid id, IGroupResolutionReviewService service, CancellationToken ct) =>
            await service.GetAsync(id, ct) is { } review ? Results.Ok(review) : Results.NotFound());
        admin.MapPost("/markets/{id:guid}/group-review", async (Guid id, GroupReviewRequest request,
            System.Security.Claims.ClaimsPrincipal principal, IGroupResolutionReviewService service, CancellationToken ct) =>
            Results.Ok(new { proposalId = await service.ProposeAsync(id, request, principal.GetUserId(), ct) })).RequireAntiforgery();
        admin.MapPost("/markets/{id:guid}/group-review/{proposalId:guid}/confirm", async (Guid id, Guid proposalId,
            System.Security.Claims.ClaimsPrincipal principal, IGroupResolutionReviewService service, CancellationToken ct) =>
        {
            await service.ConfirmAsync(id, proposalId, principal.GetUserId(), ct);
            return Results.NoContent();
        }).RequireAntiforgery();

        admin.MapGet("/markets/{id:guid}/football-protocol", async (Guid id, IFootballProtocolService service, CancellationToken ct) =>
            await service.GetAsync(id, ct) is { } review ? Results.Ok(review) : Results.NotFound());
        admin.MapPost("/football-matches/{id:guid}/protocol", async (Guid id, FootballProtocolRequest request,
            System.Security.Claims.ClaimsPrincipal principal, IFootballProtocolService service, CancellationToken ct) =>
            Results.Ok(new { proposalId = await service.ProposeAsync(id, request, principal.GetUserId(), ct) })).RequireAntiforgery();
        admin.MapPost("/football-matches/{id:guid}/protocol/{proposalId:guid}/confirm", async (Guid id, Guid proposalId,
            System.Security.Claims.ClaimsPrincipal principal, IFootballProtocolService service, CancellationToken ct) =>
        {
            await service.ConfirmAsync(id, proposalId, principal.GetUserId(), ct);
            return Results.NoContent();
        }).RequireAntiforgery();

        admin.MapGet("/categories", async (PredictionMarketDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Categories.AsNoTracking().OrderBy(x => x.SortOrder).ThenBy(x => x.Title)
                .Select(x => new { x.Id, x.Slug, x.Title, x.SortOrder, x.IsActive }).ToListAsync(ct)));

        admin.MapPost("/categories", async (CategoryRequest request, PredictionMarketDbContext db, HttpContext http, TimeProvider clock, CancellationToken ct) =>
        {
            var category = Category.Create(request.Slug, request.Title); category.Update(request.Title, request.SortOrder, request.IsActive);
            db.Categories.Add(category);
            db.OutboxMessages.Add(AdminActionAudit.Administration(http.User.GetUserId(), "category", category.Id, "create", "absent", category.Title, clock.GetUtcNow())); await db.SaveChangesAsync(ct); return Results.Created($"/api/catalog/categories/{category.Id}", new { category.Id });
        }).RequireAntiforgery();
        admin.MapPut("/categories/{id:guid}", async (Guid id, CategoryRequest request, PredictionMarketDbContext db, HttpContext http, TimeProvider clock, CancellationToken ct) =>
        {
            var category = await db.Categories.FindAsync([id], ct); if (category is null) return Results.NotFound();
            category.Update(request.Title, request.SortOrder, request.IsActive);
            db.OutboxMessages.Add(AdminActionAudit.Administration(http.User.GetUserId(), "category", category.Id, "update", "existing", category.Title, clock.GetUtcNow())); await db.SaveChangesAsync(ct); return Results.NoContent();
        }).RequireAntiforgery();

        admin.MapPost("/events", async (EventRequest request, PredictionMarketDbContext db, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        {
            if (!await db.Categories.AnyAsync(x => x.Id == request.CategoryId, ct)) return Results.BadRequest(new { error = "category_not_found" });
            var predictionEvent = PredictionEvent.Create(request.CategoryId, request.Slug, request.Title, request.Description, clock.GetUtcNow());
            predictionEvent.Update(request.Title, request.Description, request.ImageUrl, request.StartsAt, clock.GetUtcNow());
            db.Events.Add(predictionEvent);
            db.OutboxMessages.Add(AdminActionAudit.Administration(http.User.GetUserId(), "event", predictionEvent.Id, "create", "absent", predictionEvent.Title, clock.GetUtcNow())); await db.SaveChangesAsync(ct); return Results.Created($"/api/catalog/events/{predictionEvent.Id}", new { predictionEvent.Id });
        }).RequireAntiforgery();
        admin.MapPut("/events/{id:guid}", async (Guid id, EventRequest request, PredictionMarketDbContext db, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        {
            var predictionEvent = await db.Events.FindAsync([id], ct); if (predictionEvent is null) return Results.NotFound();
            predictionEvent.Update(request.Title, request.Description, request.ImageUrl, request.StartsAt, clock.GetUtcNow());
            db.OutboxMessages.Add(AdminActionAudit.Administration(http.User.GetUserId(), "event", predictionEvent.Id, "update", "existing", predictionEvent.Title, clock.GetUtcNow())); await db.SaveChangesAsync(ct); return Results.NoContent();
        }).RequireAntiforgery();

        admin.MapPost("/markets", async (MarketRequest request, PredictionMarketDbContext db, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        {
            if (!await db.Events.AnyAsync(x => x.Id == request.EventId, ct)) return Results.BadRequest(new { error = "event_not_found" });
            if (!Enum.IsDefined(request.Template)) return Results.BadRequest(new { error = "invalid_market_template" });
            var economicReleaseGuard = GuardEconomicReleaseCreation(request.Template);
            if (economicReleaseGuard is not null) return economicReleaseGuard;
            var naturalGuard = GuardNaturalMarketCreation(request.Template);
            if (naturalGuard is not null) return naturalGuard;
            var footballGuard = GuardFootballMatchCreation(request.Template);
            if (footballGuard is not null) return footballGuard;
            var now = clock.GetUtcNow();
            var market = Market.Create(request.EventId, request.Slug, request.Title, request.Rules, request.Template, request.OpensAt, request.ClosesAt, now);
            foreach (var outcome in request.Outcomes.OrderBy(x => x.SortOrder)) market.AddOutcome(outcome.Slug, outcome.Title, outcome.InitialProbabilityBps, outcome.SortOrder);
            if (request.Template == MarketTemplate.PriceDirection) market.ConfigureBinance(request.SourceSymbol ?? throw new DomainException("Source symbol is required."), request.SourceInterval ?? "1h", market.ClosesAt);
            db.Markets.Add(market);
            db.OutboxMessages.Add(AdminActionAudit.Administration(http.User.GetUserId(), "market", market.Id, "create", "absent", market.Title, clock.GetUtcNow())); await db.SaveChangesAsync(ct); return Results.Created($"/api/markets/{market.Id}", new { market.Id, market.Status });
        }).RequireAntiforgery();

        admin.MapPost("/markets/{id:guid}/lifecycle/{action}", async (Guid id, string action, AdminActionRequest request,
            PredictionMarketDbContext db, System.Security.Claims.ClaimsPrincipal principal,
            IOrderCommandService commands, IMarketProvisioningService provisioning, IMarketMakerService marketMaker,
            TimeProvider clock, CancellationToken ct) =>
        {
            if (!AdminActionAudit.TryNormalizeReason(request.Reason, out var reason))
                return Results.BadRequest(new
                {
                    error = "admin_reason_required",
                    detail = $"Укажите содержательную причину длиной от 5 до {AdminActionAudit.MaxReasonLength} символов."
                });

            var actionKey = action.ToLowerInvariant();
            var initialMarket = await db.Markets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (initialMarket is null) return Results.NotFound();
            var beforeStatus = initialMarket.Status;
            var actorId = principal.GetUserId();
            var economicReleaseGuard = await GuardEconomicReleaseLifecycleAsync(id, actionKey, db, ct);
            if (economicReleaseGuard is not null) return economicReleaseGuard;
            var naturalLifecycleGuard = await GuardNaturalMarketLifecycleAsync(id, actionKey, db, ct);
            if (naturalLifecycleGuard is not null) return naturalLifecycleGuard;
            var footballLifecycleGuard = await GuardFootballMatchLifecycleAsync(id, actionKey, db, ct);
            if (footballLifecycleGuard is not null) return footballLifecycleGuard;
            if (actionKey is "schedule" or "open")
            {
                var publication = actionKey == "schedule"
                    ? await provisioning.ScheduleAsync(id, ct)
                    : await provisioning.OpenAsync(id, ct);
                MarketMakerRefreshResult? refresh = null;
                if (publication.Status == MarketStatus.Open) refresh = await marketMaker.RefreshMarketAsync(id, ct);
                db.ChangeTracker.Clear();
                var afterStatus = await db.Markets.AsNoTracking().Where(x => x.Id == id).Select(x => x.Status).SingleAsync(ct);
                db.OutboxMessages.Add(AdminActionAudit.MarketLifecycle(actorId, id, actionKey, beforeStatus, afterStatus, reason, clock.GetUtcNow()));
                await db.SaveChangesAsync(ct);
                return Results.Ok(new
                {
                    publication.MarketId,
                    Id = publication.MarketId,
                    publication.Status,
                    publication.AlreadyApplied,
                    publication.SystemAccountId,
                    publication.CompleteSets,
                    publication.CollateralAtoms,
                    MarketMaker = refresh
                });
            }

            if (actionKey == "close")
            {
                var result = await CloseMarketAsync(id, actorId, reason!, db, commands, clock, ct);
                if (result.ExpectedResolutionAt is { } expectedResolutionAt)
                    return Results.Conflict(new { error = "observation_in_progress", expectedResolutionAt });
                return Results.Ok(new { Id = result.MarketId, result.Status });
            }

            await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
            await MarketTransactionLock.AcquireAsync(db, id, ct);
            var market = await MarketTransactionLock.LoadMarketAsync(db, id, ct) ?? throw new DomainException("Market was not found.");
            beforeStatus = market.Status;
            var now = clock.GetUtcNow();
            var changed = true;
            switch (actionKey)
            {
                case "suspend":
                    if (market.Status == MarketStatus.Suspended) changed = false; else market.Suspend(now);
                    break;
                case "resume":
                    if (market.Status == MarketStatus.Open) changed = false; else market.Resume(now);
                    break;
                default: return Results.BadRequest(new { error = "unknown_lifecycle_action" });
            }
            if (changed)
                db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.lifecycle-changed", market.Id,
                    RealtimePayloadJson.Serialize(new { MarketId = market.Id, Status = market.Status.ToString(), Action = actionKey }), clock.GetUtcNow()));
            db.OutboxMessages.Add(AdminActionAudit.MarketLifecycle(actorId, market.Id, actionKey, beforeStatus, market.Status, reason, clock.GetUtcNow()));
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return Results.Ok(new { market.Id, market.Status });
        }).RequireAntiforgery();

        admin.MapPost("/markets/{id:guid}/resolution-preview", async (Guid id, ResolutionPreviewRequest request, PredictionMarketDbContext db,
            System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock, CancellationToken ct) =>
        {
            return await PreviewResolutionAsync(id, request, db, principal.GetUserId(), clock.GetUtcNow(), ct);
        }).RequireAntiforgery();

        admin.MapPost("/resolutions/{id:guid}/confirm", async (Guid id, PredictionMarketDbContext db,
            System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock, CancellationToken ct) =>
        {
            return await ConfirmResolutionAsync(id, db, principal.GetUserId(), clock.GetUtcNow(), ct, clock);
        }).RequireAntiforgery();
        admin.MapPost("/resolutions/{id:guid}/reject", (Guid id, AdminActionRequest input, HttpContext http,
            PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct) =>
            RejectManualResolutionAsync(id, input.Reason, http.User.GetUserId(), db, clock, ct)).RequireAntiforgery();
        admin.MapGet("/markets/{id:guid}/resolution-rejections", GetRejectedManualResolutionsAsync);
        admin.MapGet("/markets/{id:guid}/reconciliation", async (Guid id, IMarketSettlementService settlements, CancellationToken ct) =>
            Results.Ok(await settlements.ReconcileAsync(id, ct)));
        operations.MapGet("/platform-safety", async (IPlatformSafetyService safety, CancellationToken ct) =>
            Results.Ok(await safety.GetAsync(ct)));
        operations.MapPost("/platform-safety/recover", async (AdminActionRequest request,
            System.Security.Claims.ClaimsPrincipal principal, IPlatformSafetyService safety, CancellationToken ct) =>
        {
            if (!AdminActionAudit.TryNormalizeReason(request.Reason, out var reason))
                return Results.BadRequest(new
                {
                    error = "admin_reason_required",
                    detail = $"A meaningful reason between 5 and {AdminActionAudit.MaxReasonLength} characters is required."
                });
            return Results.Ok(await safety.RecoverAsync(principal.GetUserId(), reason, ct));
        }).RequireAntiforgery();
        mm.MapGet("/market-maker/accounts", async (PredictionMarketDbContext db, CancellationToken ct) => Results.Ok(
            await db.WalletAccounts.AsNoTracking().Where(x => x.Kind == WalletAccountKind.SystemMarketMaker)
                .OrderBy(x => x.CreatedAt).Select(x => new
                {
                    x.Id, x.Name, x.AvailableAtoms, x.ReservedAtoms,
                    ConfiguredMarkets = db.MarketMakerConfigs.Count(config => config.SystemAccountId == x.Id)
                }).ToListAsync(ct)));
        mm.MapGet("/markets/{id:guid}/market-maker", GetMarketMakerAsync);
        mm.MapPost("/markets/{id:guid}/market-maker/valuation", async (Guid id, HttpContext context,
            IMarketMakerValuationService service, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.PreviewAsync(id, ct));
        }).RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();
        mm.MapGet("/markets/{id:guid}/market-maker/capital", async (Guid id, HttpContext context,
            PredictionMarketDbContext db, IMarketMakerCapitalService service, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return await db.Markets.AnyAsync(x => x.Id == id, ct) ? Results.Ok(await service.GetAsync(id, ct)) : Results.NotFound();
        });
        mm.MapPost("/markets/{id:guid}/market-maker/capital/proposals", async (Guid id, MarketMakerCapitalRequest request,
            System.Security.Claims.ClaimsPrincipal principal, IMarketMakerCapitalService service, CancellationToken ct) =>
            Results.Ok(await service.ProposeAsync(id, principal.GetUserId(), request, ct))).RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();
        mm.MapPost("/markets/{id:guid}/market-maker/capital/proposals/{proposalId:guid}/confirm", async (Guid id, Guid proposalId,
            System.Security.Claims.ClaimsPrincipal principal, IMarketMakerCapitalService service, CancellationToken ct) =>
            Results.Ok(await service.ConfirmAsync(id, proposalId, principal.GetUserId(), ct))).RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();
        mm.MapPost("/markets/{id:guid}/market-maker/capital/proposals/{proposalId:guid}/valuation", async (Guid id, Guid proposalId,
            MarketMakerCapitalRequest request, HttpContext context, System.Security.Claims.ClaimsPrincipal principal,
            IMarketMakerCapitalService service, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.ProposeAsync(id, principal.GetUserId(), request with { ReplacesProposalId = proposalId }, ct));
        }).RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();
        mm.MapPut("/markets/{id:guid}/market-maker", async (Guid id, MarketMakerConfiguration request, PredictionMarketDbContext db,
            IMarketMakerService service, IConfiguration configuration, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct) =>
        {
            if (request.Enabled && !MarketMakerRuntimeOptions.Read(configuration).Enabled)
                return Results.Conflict(new { error = "market_maker_runtime_disabled" });
            if (!await db.Markets.AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
            var account = await db.WalletAccounts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.SystemAccountId, ct);
            if (account?.Kind is not (WalletAccountKind.SystemMarketMaker or WalletAccountKind.MarketMakerRisk)) return Results.BadRequest(new { error = "system_market_maker_account_required" });
            var existingAccountId = await db.MarketMakerConfigs.Where(x => x.MarketId == id)
                .Select(x => (Guid?)x.SystemAccountId).SingleOrDefaultAsync(ct);
            if (existingAccountId.HasValue && existingAccountId != request.SystemAccountId)
                return Results.Conflict(new { error = "system_account_is_immutable" });
            return Results.Ok(await service.ConfigureMarketAsync(id, request, principal.GetUserId(), ct));
        }).RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();
        mm.MapPost("/markets/{id:guid}/market-maker/kill-switch", async (Guid id, KillSwitchRequest request,
            IMarketMakerService service, IConfiguration configuration, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct) =>
        {
            if (!request.Active && !MarketMakerRuntimeOptions.Read(configuration).Enabled)
                return Results.Conflict(new { error = "market_maker_runtime_disabled" });
            return await service.SetKillSwitchAsync(id, request.Active, principal.GetUserId(), request.Reason, ct) is { } result
                ? Results.Ok(result) : Results.NotFound();
        }).RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();

        // Activation only decides whether the next occurrence opens. Occurrences that already exist keep running to
        // settlement, because turning a country or city off must never strand participant exposure.
        operations.MapPut("/natural/countries/{code}", async (string code, NaturalActivationRequest request,
            PredictionMarketDbContext db, System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock,
            CancellationToken ct) =>
        {
            if (!AdminActionAudit.TryNormalizeReason(request.Reason, out var reason))
                return Results.BadRequest(new
                {
                    error = "admin_reason_required",
                    detail = $"Укажите содержательную причину длиной от 5 до {AdminActionAudit.MaxReasonLength} символов."
                });
            var normalized = code?.Trim().ToUpperInvariant() ?? string.Empty;
            var country = await db.NaturalEarthquakeCountries.SingleOrDefaultAsync(x => x.Code == normalized, ct);
            if (country is null) return Results.NotFound();
            var before = country.IsActive;
            var now = clock.GetUtcNow();
            country.SetActive(request.IsActive, now);
            db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.natural-country-activation", JsonSerializer.Serialize(new
            {
                actorId = principal.GetUserId(),
                entityType = "natural-earthquake-country",
                entityId = country.Id,
                action = request.IsActive ? "activate" : "deactivate",
                reason,
                before = before ? "active" : "inactive",
                after = country.IsActive ? "active" : "inactive",
                timestamp = now
            }), now));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { country.Code, country.IsActive });
        }).RequireAntiforgery();

        operations.MapPut("/natural/cities/{code}", async (string code, NaturalActivationRequest request,
            PredictionMarketDbContext db, System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock,
            CancellationToken ct) =>
        {
            if (!AdminActionAudit.TryNormalizeReason(request.Reason, out var reason))
                return Results.BadRequest(new
                {
                    error = "admin_reason_required",
                    detail = $"Укажите содержательную причину длиной от 5 до {AdminActionAudit.MaxReasonLength} символов."
                });
            var normalized = code?.Trim().ToLowerInvariant() ?? string.Empty;
            var city = await db.NaturalWeatherCities.SingleOrDefaultAsync(x => x.Code == normalized, ct);
            if (city is null) return Results.NotFound();
            // A city whose time zone this host cannot resolve would create markets with an unusable local calendar.
            if (request.IsActive && !TryResolveTimeZone(city.TimeZoneId))
                return Results.Conflict(new
                {
                    error = "natural_city_time_zone_unavailable",
                    detail = $"Часовой пояс {city.TimeZoneId} недоступен на этом хосте, город нельзя активировать."
                });
            var before = city.IsActive;
            var now = clock.GetUtcNow();
            city.SetActive(request.IsActive, now);
            db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.natural-city-activation", JsonSerializer.Serialize(new
            {
                actorId = principal.GetUserId(),
                entityType = "natural-weather-city",
                entityId = city.Id,
                action = request.IsActive ? "activate" : "deactivate",
                reason,
                before = before ? "active" : "inactive",
                after = city.IsActive ? "active" : "inactive",
                timestamp = now
            }), now));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { city.Code, city.IsActive });
        }).RequireAntiforgery();
        return endpoints;
    }

    private static bool TryResolveTimeZone(string timeZoneId)
    {
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            return true;
        }
        catch (TimeZoneNotFoundException) { return false; }
        catch (InvalidTimeZoneException) { return false; }
    }

    internal static IResult? GuardEconomicReleaseCreation(MarketTemplate template) =>
        template == MarketTemplate.EconomicRelease
            ? Results.Conflict(new
            {
                error = "economic_release_automation_only",
                detail = "Рынки экономического релиза создаются только автоматикой как целая группа из трёх вариантов."
            })
            : null;

    internal const string FootballGroupProtocolGuidance =
        "Откройте официальный протокол на странице любого из трёх рынков матча. Один администратор указывает счёт за 90 минут с компенсированным временем, второй проверяет и подтверждает его для всей группы.";

    internal static IResult? GuardFootballMatchCreation(MarketTemplate template) =>
        template == MarketTemplate.FootballMatch
            ? Results.Conflict(new
            {
                error = "football_match_automation_only",
                detail = "Футбольная автоматизация публикует три рынка вместе с матчем. " + FootballGroupProtocolGuidance
            })
            : null;

    /// <summary>
    /// A natural market's threshold, probability, title and boundaries are derived from provider evidence and frozen at
    /// publication. Creating one by hand would produce a market with no occurrence behind it and nothing to settle it.
    /// </summary>
    internal static IResult? GuardNaturalMarketCreation(MarketTemplate template) =>
        template is MarketTemplate.NaturalEarthquake or MarketTemplate.NaturalWeather
            ? Results.Conflict(new
            {
                error = "natural_market_automation_only",
                detail = "Природные рынки создаются только автоматикой на основе рассчитанных условий источника."
            })
            : null;

    /// <summary>
    /// Lifecycle of a natural market is owned by its automation cycle, which also has to release resting orders at the
    /// betting boundary. A manual transition would desynchronise the occurrence from its markets.
    /// </summary>
    internal static async Task<IResult?> GuardNaturalMarketLifecycleAsync(
        Guid marketId,
        string action,
        PredictionMarketDbContext db,
        CancellationToken cancellationToken)
    {
        var actionKey = action.Trim().ToLowerInvariant();
        if (actionKey is not ("schedule" or "open" or "suspend" or "resume" or "close")) return null;
        if (!await IsNaturalMarketAsync(marketId, db, cancellationToken)) return null;
        return Results.Conflict(new
        {
            error = "natural_market_lifecycle_automation_only",
            detail = "Жизненным циклом природного рынка управляет только автоматика; наблюдение идёт до конца периода."
        });
    }

    /// <summary>
    /// Both markets of a natural occurrence are resolved in one transaction from a confirmed provider reading, and the
    /// occurrence row records the evidence. Resolving one by hand would leave the occurrence unresolved forever.
    /// </summary>
    internal static async Task<IResult?> GuardNaturalMarketResolutionAsync(
        Guid marketId,
        PredictionMarketDbContext db,
        CancellationToken cancellationToken) =>
        await IsNaturalMarketAsync(marketId, db, cancellationToken)
            ? Results.Conflict(new
            {
                error = "natural_market_resolution_automation_only",
                detail = "Природный рынок разрешается только автоматикой по подтверждённым данным источника."
            })
            : null;

    private static async Task<bool> IsNaturalMarketAsync(
        Guid marketId,
        PredictionMarketDbContext db,
        CancellationToken cancellationToken) =>
        await db.NaturalEarthquakeMarkets.AsNoTracking().AnyAsync(link => link.MarketId == marketId, cancellationToken) ||
        await db.NaturalWeatherMarkets.AsNoTracking().AnyAsync(link => link.MarketId == marketId, cancellationToken);

    internal static async Task<IResult?> GuardEconomicReleaseLifecycleAsync(
        Guid marketId,
        string action,
        PredictionMarketDbContext db,
        CancellationToken cancellationToken)
    {
        var actionKey = action.Trim().ToLowerInvariant();
        if (actionKey is not ("schedule" or "open" or "suspend" or "resume" or "close")) return null;
        if (!await db.EconomicReleaseMarkets.AsNoTracking()
                .AnyAsync(link => link.MarketId == marketId, cancellationToken)) return null;

        // Every one of these actions changes order acceptance or lifecycle state. Applying one to a single variant
        // would split the three-market release, so fail closed until an atomic group lifecycle command exists.
        return Results.Conflict(new
        {
            error = "economic_release_group_lifecycle_required",
            detail = "Рынками экономического релиза можно управлять только целой группой из трёх вариантов."
        });
    }

    internal static async Task<IResult?> GuardFootballMatchLifecycleAsync(
        Guid marketId,
        string action,
        PredictionMarketDbContext db,
        CancellationToken cancellationToken)
    {
        var actionKey = action.Trim().ToLowerInvariant();
        if (actionKey is not ("schedule" or "open" or "suspend" or "resume" or "close")) return null;
        if (!await db.FootballMatchMarkets.AsNoTracking()
                .AnyAsync(link => link.MarketId == marketId, cancellationToken)) return null;
        return Results.Conflict(new
        {
            error = "football_match_group_lifecycle_required",
            detail = "Торги на трёх рынках матча закрываются вместе. " + FootballGroupProtocolGuidance
        });
    }

    private static bool IsJsonObject(string? value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is < 2 or > 20_000) return false;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(normalized,
                new System.Text.Json.JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object;
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    private static bool IsPublicSourceUrl(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        (value.Trim().Length <= 2_048 && Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
         (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && string.IsNullOrEmpty(uri.UserInfo));

    internal static async Task<IResult> PreviewResolutionAsync(
        Guid marketId,
        ResolutionPreviewRequest request,
        PredictionMarketDbContext db,
        Guid proposingAdminId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        var market = await db.Markets.Include(x => x.Outcomes)
            .SingleOrDefaultAsync(x => x.Id == marketId, cancellationToken);
        if (market is null) return Results.NotFound();
        // The reviewer sees this evidence and confirmed sources are public. Validate before persisting jsonb.
        if (!IsJsonObject(request.EvidenceJson)) return Results.BadRequest(new { error = "invalid_resolution_evidence" });
        if (!IsPublicSourceUrl(request.SourceUrl)) return Results.BadRequest(new { error = "invalid_resolution_source_url" });
        if (request.ClientRequestId == Guid.Empty)
            return Results.BadRequest(new { error = "resolution_request_invalid" });
        var proposalId = request.ClientRequestId is Guid key ? ManualProposalId(marketId, proposingAdminId, key) : (Guid?)null;
        var active = await db.MarketResolutions.AsNoTracking().Include(x => x.Payouts)
            .SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
        if (active is not null && active.Id == proposalId)
        {
            if (active.Method != (request.Void ? ResolutionMethod.Void : ResolutionMethod.Manual) ||
                active.WinningOutcomeId != (request.Void ? null : request.WinningOutcomeId) || active.SourceUrl != request.SourceUrl ||
                !JsonElement.DeepEquals(JsonElement.Parse(active.EvidenceJson), JsonElement.Parse(request.EvidenceJson)))
                return Results.Conflict(new { error = "resolution_request_conflict" });
            return Results.Ok(new { active.Id, active.Status, active.Payouts });
        }
        var previous = await db.Set<RejectedManualResolution>().AsNoTracking().Where(x => x.MarketId == marketId)
            .OrderByDescending(x => x.Revision).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);
        if (previous != request.ExpectedRejectedProposalId || proposalId.HasValue &&
            await db.Set<RejectedManualResolution>().AnyAsync(x => x.Id == proposalId, cancellationToken))
            return Results.Conflict(new { error = "resolution_proposal_changed" });
        if (market.Status != MarketStatus.Closed)
            return Results.Conflict(new { error = "market_must_be_closed" });
        if (ExpectedResolutionIsPending(market, now, out var expectedResolutionAt))
            return Results.Conflict(new { error = "resolution_not_due", expectedResolutionAt });
        // An economic release resolves its three variant markets in one transaction so exactly one pays out.
        // Resolving a single variant by hand would settle it while its siblings stay closed, and the automation
        // would then retry forever against the mixed state.
        if (await db.EconomicReleaseMarkets.AnyAsync(x => x.MarketId == marketId, cancellationToken))
            return Results.Conflict(new
            {
                error = "economic_release_group_resolution_required",
                detail = "Рынок экономического релиза разрешается только целой группой из трёх вариантов."
            });
        if (await db.FootballMatchMarkets.AnyAsync(x => x.MarketId == marketId, cancellationToken))
            return Results.Conflict(new
            {
                error = "football_match_group_resolution_required",
                detail = FootballGroupProtocolGuidance
            });
        var naturalResolutionGuard = await GuardNaturalMarketResolutionAsync(marketId, db, cancellationToken);
        if (naturalResolutionGuard is not null) return naturalResolutionGuard;
        if (active is not null)
            return Results.Conflict(new { error = "resolution_already_exists" });
        if (!request.Void && (request.WinningOutcomeId is null || market.Outcomes.All(x => x.Id != request.WinningOutcomeId)))
            return Results.BadRequest(new { error = "invalid_winner" });
        var resolution = MarketResolution.Propose(marketId, request.Void ? ResolutionMethod.Void : ResolutionMethod.Manual,
            request.Void ? null : request.WinningOutcomeId, proposingAdminId, request.EvidenceJson, request.SourceUrl, now, proposalId);
        if (request.Void)
        {
            var sorted = market.Outcomes.OrderBy(x => x.SortOrder).ToArray();
            var each = MarketConstants.PayoutAtoms / sorted.Length;
            var remainder = MarketConstants.PayoutAtoms % sorted.Length;
            for (var index = 0; index < sorted.Length; index++)
                resolution.AddPayout(sorted[index].Id, each + (index < remainder ? 1 : 0));
        }
        else
        {
            foreach (var outcome in market.Outcomes)
                resolution.AddPayout(outcome.Id, outcome.Id == request.WinningOutcomeId ? MarketConstants.PayoutAtoms : 0);
        }

        db.MarketResolutions.Add(resolution);
        db.OutboxMessages.Add(AdminActionAudit.Administration(proposingAdminId, "market-resolution", resolution.Id,
            "resolution-preview", "unresolved", resolution.Method.ToString(), now));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return Results.Ok(new { resolution.Id, resolution.Status, resolution.Payouts });
    }

    internal static async Task<IResult> ConfirmResolutionAsync(
        Guid resolutionId,
        PredictionMarketDbContext db,
        Guid confirmingAdminId,
        DateTimeOffset now,
        CancellationToken cancellationToken, TimeProvider? clock = null)
    {
        var marketId = await db.MarketResolutions.AsNoTracking().Where(x => x.Id == resolutionId)
            .Select(x => (Guid?)x.MarketId).SingleOrDefaultAsync(cancellationToken);
        if (marketId is null) return await MissingProposalAsync(resolutionId, db, cancellationToken);
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var operational = await PredictionMarket.Infrastructure.Safety.PlatformSafetyGate.CanProvisionAsync(db, cancellationToken);
        await MarketTransactionLock.AcquireAsync(db, marketId.Value, cancellationToken);
        var resolution = await db.MarketResolutions.Include(x => x.Payouts)
            .SingleOrDefaultAsync(x => x.Id == resolutionId, cancellationToken);
        if (resolution is null) return await MissingProposalAsync(resolutionId, db, cancellationToken);
        if (resolution.ProposedByUserId == confirmingAdminId)
            return Results.Conflict(new { error = "second_admin_required", detail = "Автор предварительного решения не может подтвердить его самостоятельно." });

        var market = await db.Markets.SingleAsync(x => x.Id == resolution.MarketId, cancellationToken);
        if (resolution.Status == ResolutionStatus.Confirmed && resolution.Method is ResolutionMethod.Manual or ResolutionMethod.Void)
            return await HasManualConfirmationReceiptAsync(resolutionId, confirmingAdminId, db, cancellationToken)
                ? Results.Ok(new { resolution.Id, ResolutionStatus = resolution.Status, MarketStatus = market.Status })
                : Results.Conflict(new { error = "resolution_proposal_changed" });
        if (!operational) return Results.Json(new { error = "platform_safe_stop" }, statusCode: 503);
        if (ExpectedResolutionIsPending(market, now, out var expectedResolutionAt))
            return Results.Conflict(new { error = "resolution_not_due", expectedResolutionAt });
        // Guarded here too: a proposal that predates this rule must not be confirmable into a half-resolved group.
        if (await db.EconomicReleaseMarkets.AnyAsync(x => x.MarketId == market.Id, cancellationToken))
            return Results.Conflict(new
            {
                error = "economic_release_group_resolution_required",
                detail = "Рынок экономического релиза разрешается только целой группой из трёх вариантов."
            });
        if (await db.FootballMatchMarkets.AnyAsync(x => x.MarketId == market.Id, cancellationToken))
            return Results.Conflict(new
            {
                error = "football_match_group_resolution_required",
                detail = FootballGroupProtocolGuidance
            });
        // Guarded here too: a proposal that predates this rule must not be confirmable into a half-resolved occurrence.
        var naturalResolutionGuard = await GuardNaturalMarketResolutionAsync(market.Id, db, cancellationToken);
        if (naturalResolutionGuard is not null) return naturalResolutionGuard;

        if (resolution.Status != ResolutionStatus.Proposed || market.Status != MarketStatus.Closed)
            return Results.Conflict(new { error = "market_must_be_closed" });
        now = clock?.GetUtcNow() ?? now;
        resolution.Confirm(now);
        market.BeginResolving(now);
        db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.resolution-confirmed", market.Id,
            RealtimePayloadJson.Serialize(new { MarketId = market.Id, ResolutionId = resolution.Id }), now));
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.resolution-confirmed",
            JsonSerializer.Serialize(new
            {
                MarketId = market.Id, ResolutionId = resolution.Id, ActorUserId = confirmingAdminId, ProposedByUserId = resolution.ProposedByUserId,
                actorId = confirmingAdminId, entityType = "market-resolution", entityId = resolution.Id, action = "confirm",
                before = "Proposed", after = "Confirmed", reason = "Independent confirmation", timestamp = now
            }), now));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return Results.Ok(new { resolution.Id, ResolutionStatus = resolution.Status, MarketStatus = market.Status });
    }

    private static bool ExpectedResolutionIsPending(Market market, DateTimeOffset now, out DateTimeOffset? expectedResolutionAt)
    {
        expectedResolutionAt = market.ExpectedResolutionAt ?? (market.Template == MarketTemplate.PriceDirection ? market.ClosesAt : null);
        return expectedResolutionAt.HasValue && now < expectedResolutionAt.Value;
    }

    internal static async Task<AdminMarketCloseResult> CloseMarketAsync(
        Guid marketId,
        Guid actorId,
        string reason,
        PredictionMarketDbContext db,
        IOrderCommandService commands,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transition = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        var beforeStatus = market.Status;
        var transitionNow = clock.GetUtcNow();
        if ((market.Status is MarketStatus.Open or MarketStatus.Suspended or MarketStatus.Closing) &&
            ExpectedResolutionIsPending(market, transitionNow, out var expectedResolutionAt))
        {
            if (transition is not null) await transition.CommitAsync(cancellationToken);
            return new AdminMarketCloseResult(marketId, market.Status, false, 0, expectedResolutionAt);
        }
        if (market.Status is MarketStatus.Closed or MarketStatus.Resolving or MarketStatus.Settling or MarketStatus.Settled or MarketStatus.Cancelled)
        {
            db.OutboxMessages.Add(AdminActionAudit.MarketLifecycle(
                actorId, marketId, "close", beforeStatus, market.Status, reason, clock.GetUtcNow()));
            await db.SaveChangesAsync(cancellationToken);
            if (transition is not null) await transition.CommitAsync(cancellationToken);
            return new AdminMarketCloseResult(marketId, market.Status, false, 0, null);
        }
        if (market.Status is MarketStatus.Open or MarketStatus.Suspended) market.BeginClosing(transitionNow);
        else if (market.Status != MarketStatus.Closing) throw new DomainException("Market is not tradeable.");

        await db.SaveChangesAsync(cancellationToken);
        var openOrders = await db.Orders.AsNoTracking()
            .Where(x => x.MarketId == marketId && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
            .OrderBy(x => x.BookSequence).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.AccountId })
            .ToListAsync(cancellationToken);
        if (transition is not null) await transition.CommitAsync(cancellationToken);

        foreach (var order in openOrders) await commands.ExpireAsync(order.AccountId, order.Id, cancellationToken);

        db.ChangeTracker.Clear();
        await using var completion = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        if (await db.Orders.AsNoTracking().AnyAsync(x => x.MarketId == marketId &&
                (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled), cancellationToken))
            throw new DomainException("Open orders remain after market-close expiration.");

        var changed = false;
        if (market.Status == MarketStatus.Closing)
        {
            market.CompleteClosing(clock.GetUtcNow());
            changed = true;
            db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.lifecycle-changed", market.Id,
                RealtimePayloadJson.Serialize(new
                {
                    MarketId = market.Id,
                    Status = market.Status.ToString(),
                    Action = "close",
                    ExpiredOrders = openOrders.Count
                }), clock.GetUtcNow()));
        }
        else if (market.Status is not (MarketStatus.Closed or MarketStatus.Resolving or MarketStatus.Settling or MarketStatus.Settled or MarketStatus.Cancelled))
        {
            throw new DomainException("Market is not closing.");
        }

        db.OutboxMessages.Add(AdminActionAudit.MarketLifecycle(
            actorId, marketId, "close", beforeStatus, market.Status, reason, clock.GetUtcNow()));
        await db.SaveChangesAsync(cancellationToken);
        if (completion is not null) await completion.CommitAsync(cancellationToken);
        return new AdminMarketCloseResult(marketId, market.Status, changed, openOrders.Count, null);
    }
}

internal sealed record AdminMarketCloseResult(
    Guid MarketId,
    MarketStatus Status,
    bool Changed,
    int OrdersExpired,
    DateTimeOffset? ExpectedResolutionAt);

public sealed record CategoryRequest(string Slug, string Title, int SortOrder = 0, bool IsActive = true);
public sealed record EventRequest(Guid CategoryId, string Slug, string Title, string? Description, string? ImageUrl, DateTimeOffset? StartsAt);
public sealed record OutcomeRequest(string Slug, string Title, int InitialProbabilityBps, int SortOrder);
public sealed record MarketRequest(Guid EventId, string Slug, string Title, string Rules, MarketTemplate Template, DateTimeOffset OpensAt,
    DateTimeOffset ClosesAt, IReadOnlyList<OutcomeRequest> Outcomes, string? SourceSymbol, string? SourceInterval);
public sealed record ResolutionPreviewRequest(Guid? WinningOutcomeId, bool Void, string EvidenceJson, string? SourceUrl,
    Guid? ClientRequestId = null, Guid? ExpectedRejectedProposalId = null);
public sealed record AdminActionRequest(string Reason);
public sealed record KillSwitchRequest(bool Active, string? Reason = null);
public sealed record NaturalActivationRequest(bool IsActive, string Reason);
