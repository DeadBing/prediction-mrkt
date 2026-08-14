using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Markets;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;
using System.Text.Json;

namespace PredictionMarket.Api;

public static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/admin").WithTags("Admin").RequireAuthorization(AuthPolicies.Admin);

        admin.MapPost("/categories", async (CategoryRequest request, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var category = Category.Create(request.Slug, request.Title); category.Update(request.Title, request.SortOrder, request.IsActive);
            db.Categories.Add(category); await db.SaveChangesAsync(ct); return Results.Created($"/api/catalog/categories/{category.Id}", new { category.Id });
        }).RequireAntiforgery();
        admin.MapPut("/categories/{id:guid}", async (Guid id, CategoryRequest request, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var category = await db.Categories.FindAsync([id], ct); if (category is null) return Results.NotFound();
            category.Update(request.Title, request.SortOrder, request.IsActive); await db.SaveChangesAsync(ct); return Results.NoContent();
        }).RequireAntiforgery();

        admin.MapPost("/events", async (EventRequest request, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (!await db.Categories.AnyAsync(x => x.Id == request.CategoryId, ct)) return Results.BadRequest(new { error = "category_not_found" });
            var predictionEvent = PredictionEvent.Create(request.CategoryId, request.Slug, request.Title, request.Description, clock.GetUtcNow());
            predictionEvent.Update(request.Title, request.Description, request.ImageUrl, request.StartsAt, clock.GetUtcNow());
            db.Events.Add(predictionEvent); await db.SaveChangesAsync(ct); return Results.Created($"/api/catalog/events/{predictionEvent.Id}", new { predictionEvent.Id });
        }).RequireAntiforgery();
        admin.MapPut("/events/{id:guid}", async (Guid id, EventRequest request, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var predictionEvent = await db.Events.FindAsync([id], ct); if (predictionEvent is null) return Results.NotFound();
            predictionEvent.Update(request.Title, request.Description, request.ImageUrl, request.StartsAt, clock.GetUtcNow()); await db.SaveChangesAsync(ct); return Results.NoContent();
        }).RequireAntiforgery();

        admin.MapPost("/markets", async (MarketRequest request, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (!await db.Events.AnyAsync(x => x.Id == request.EventId, ct)) return Results.BadRequest(new { error = "event_not_found" });
            var economicReleaseGuard = GuardEconomicReleaseCreation(request.Template);
            if (economicReleaseGuard is not null) return economicReleaseGuard;
            var naturalGuard = GuardNaturalMarketCreation(request.Template);
            if (naturalGuard is not null) return naturalGuard;
            var now = clock.GetUtcNow();
            var market = Market.Create(request.EventId, request.Slug, request.Title, request.Rules, request.Template, request.OpensAt, request.ClosesAt, now);
            foreach (var outcome in request.Outcomes.OrderBy(x => x.SortOrder)) market.AddOutcome(outcome.Slug, outcome.Title, outcome.InitialProbabilityBps, outcome.SortOrder);
            if (request.Template == MarketTemplate.PriceDirection) market.ConfigureBinance(request.SourceSymbol ?? throw new DomainException("Source symbol is required."), request.SourceInterval ?? "1h");
            db.Markets.Add(market); await db.SaveChangesAsync(ct); return Results.Created($"/api/markets/{market.Id}", new { market.Id, market.Status });
        }).RequireAntiforgery();

        admin.MapPost("/markets/{id:guid}/lifecycle/{action}", async (Guid id, string action, AdminActionRequest request,
            PredictionMarketDbContext db, System.Security.Claims.ClaimsPrincipal principal,
            IAdminMarketWorkflowService workflow, IMarketProvisioningService provisioning, IMarketMakerService marketMaker,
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
            var lifecycleGuard = await workflow.GuardLifecycleAsync(id, actionKey, ct);
            if (lifecycleGuard is not null) return ToHttpFailure(lifecycleGuard);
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
                var closed = await workflow.CloseAsync(id, actorId, reason!, clock.GetUtcNow(), ct);
                if (!closed.IsSuccess) return ToHttpFailure(closed.Failure!);
                if (closed.Value!.ExpectedResolutionAt is { } expectedResolutionAt)
                    return Results.Conflict(new { error = "observation_in_progress", expectedResolutionAt });
                return Results.Ok(new { Id = closed.Value.MarketId, closed.Value.Status });
            }

            if (actionKey is not ("suspend" or "resume"))
                return Results.BadRequest(new { error = "unknown_lifecycle_action" });
            return ToHttpResult(await workflow.HaltAsync(id, actionKey, actorId, reason!, clock.GetUtcNow(), ct),
                value => Results.Ok(new { value.Id, value.Status }));
        }).RequireAntiforgery();

        admin.MapPost("/markets/{id:guid}/resolution-preview", async (Guid id, ResolutionPreviewRequest request,
            IAdminMarketWorkflowService workflow, System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock,
            CancellationToken ct) =>
        {
            return ToHttpResult(await workflow.PreviewResolutionAsync(new ProposeManualResolutionCommand(
                id, principal.GetUserId(), request.WinningOutcomeId, request.Void, request.EvidenceJson, request.SourceUrl,
                clock.GetUtcNow()), ct), value => Results.Ok(new { value.Id, value.Status, value.Payouts }));
        }).RequireAntiforgery();

        admin.MapPost("/resolutions/{id:guid}/confirm", async (Guid id, IAdminMarketWorkflowService workflow,
            System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock, CancellationToken ct) =>
        {
            return ToHttpResult(await workflow.ConfirmResolutionAsync(id, principal.GetUserId(), clock.GetUtcNow(), ct),
                value => Results.Ok(new { value.Id, value.ResolutionStatus, value.MarketStatus }));
        }).RequireAntiforgery();
        admin.MapGet("/markets/{id:guid}/reconciliation", async (Guid id, IMarketSettlementService settlements, CancellationToken ct) =>
            Results.Ok(await settlements.ReconcileAsync(id, ct)));
        admin.MapGet("/platform-safety", async (IPlatformSafetyService safety, CancellationToken ct) =>
            Results.Ok(await safety.GetAsync(ct)));
        admin.MapPost("/platform-safety/recover", async (AdminActionRequest request,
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
        admin.MapGet("/market-maker/accounts", async (PredictionMarketDbContext db, CancellationToken ct) => Results.Ok(
            await db.WalletAccounts.AsNoTracking().Where(x => x.Kind == WalletAccountKind.SystemMarketMaker)
                .OrderBy(x => x.CreatedAt).Select(x => new
                {
                    x.Id, x.Name, x.AvailableAtoms, x.ReservedAtoms,
                    ConfiguredMarkets = db.MarketMakerConfigs.Count(config => config.SystemAccountId == x.Id)
                }).ToListAsync(ct)));
        admin.MapGet("/markets/{id:guid}/market-maker", async (Guid id, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var config = await db.MarketMakerConfigs.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == id, ct);
            if (config is null) return Results.NotFound();
            var state = await db.MarketMakerStates.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == id, ct);
            return Results.Ok(new { Config = config, State = state });
        });
        admin.MapPut("/markets/{id:guid}/market-maker", async (Guid id, MarketMakerConfigRequest request, PredictionMarketDbContext db,
            IMarketMakerService service, IConfiguration configuration, TimeProvider clock, CancellationToken ct) =>
        {
            if (request.Enabled && !MarketMakerRuntimeOptions.Read(configuration).Enabled)
                return Results.Conflict(new
                {
                    error = "market_maker_runtime_disabled",
                    detail = "System MM относится к будущему этапу и физически отключён конфигурацией запуска."
                });
            if (!await db.Markets.AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
            var account = await db.WalletAccounts.SingleOrDefaultAsync(x => x.Id == request.SystemAccountId, ct);
            if (account?.Kind != WalletAccountKind.SystemMarketMaker) return Results.BadRequest(new { error = "system_market_maker_account_required" });
            var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == id, ct);
            if (config is null) { config = MarketMakerConfig.Create(id, request.SystemAccountId, clock.GetUtcNow()); db.MarketMakerConfigs.Add(config); }
            else if (config.SystemAccountId != request.SystemAccountId) return Results.Conflict(new { error = "system_account_is_immutable" });
            config.Update(request.Enabled, request.SpreadAtoms, request.Levels, request.LevelSpacingAtoms, request.QuoteSize,
                request.MaxCashBudgetAtoms, request.MaxInventoryPerOutcome, clock.GetUtcNow());
            if (!await db.MarketMakerStates.AnyAsync(x => x.MarketId == id, ct)) db.MarketMakerStates.Add(MarketMakerState.Create(id, clock.GetUtcNow()));
            await db.SaveChangesAsync(ct); db.ChangeTracker.Clear();
            return Results.Ok(await service.RefreshMarketAsync(id, ct));
        }).RequireAntiforgery();
        admin.MapPost("/markets/{id:guid}/market-maker/kill-switch", async (Guid id, KillSwitchRequest request, PredictionMarketDbContext db,
            IMarketMakerService service, TimeProvider clock, CancellationToken ct) =>
        {
            var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == id, ct); if (config is null) return Results.NotFound();
            config.SetKillSwitch(request.Active, clock.GetUtcNow()); await db.SaveChangesAsync(ct); db.ChangeTracker.Clear();
            return Results.Ok(await service.RefreshMarketAsync(id, ct));
        }).RequireAntiforgery();

        // Activation only decides whether the next occurrence opens. Occurrences that already exist keep running to
        // settlement, because turning a country or city off must never strand participant exposure.
        admin.MapPut("/natural/countries/{code}", async (string code, NaturalActivationRequest request,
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

        admin.MapPut("/natural/cities/{code}", async (string code, NaturalActivationRequest request,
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
        var failure = await new EfAdminMarketWorkflowService(db, UnusedOrderCommands.Instance)
            .GuardLifecycleAsync(marketId, action, cancellationToken);
        return failure is null || failure.Error != "natural_market_lifecycle_automation_only"
            ? null
            : ToHttpFailure(failure);
    }

    internal static async Task<IResult?> GuardEconomicReleaseLifecycleAsync(
        Guid marketId,
        string action,
        PredictionMarketDbContext db,
        CancellationToken cancellationToken)
    {
        var failure = await new EfAdminMarketWorkflowService(db, UnusedOrderCommands.Instance)
            .GuardLifecycleAsync(marketId, action, cancellationToken);
        return failure is null || failure.Error != "economic_release_group_lifecycle_required"
            ? null
            : ToHttpFailure(failure);
    }

    internal static async Task<IResult> PreviewResolutionAsync(
        Guid marketId,
        ResolutionPreviewRequest request,
        PredictionMarketDbContext db,
        Guid proposingAdminId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        ToHttpResult(await new EfAdminMarketWorkflowService(db, UnusedOrderCommands.Instance).PreviewResolutionAsync(
            new ProposeManualResolutionCommand(marketId, proposingAdminId, request.WinningOutcomeId, request.Void,
                request.EvidenceJson, request.SourceUrl, now), cancellationToken),
            value => Results.Ok(new { value.Id, value.Status, value.Payouts }));

    internal static async Task<IResult> ConfirmResolutionAsync(
        Guid resolutionId,
        PredictionMarketDbContext db,
        Guid confirmingAdminId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        ToHttpResult(await new EfAdminMarketWorkflowService(db, UnusedOrderCommands.Instance)
                .ConfirmResolutionAsync(resolutionId, confirmingAdminId, now, cancellationToken),
            value => Results.Ok(new { value.Id, value.ResolutionStatus, value.MarketStatus }));

    internal static async Task<IResult> ApplyMarketHaltAsync(
        Guid marketId,
        string actionKey,
        Guid actorId,
        string reason,
        PredictionMarketDbContext db,
        TimeProvider clock,
        CancellationToken cancellationToken) =>
        ToHttpResult(await new EfAdminMarketWorkflowService(db, UnusedOrderCommands.Instance)
                .HaltAsync(marketId, actionKey, actorId, reason, clock.GetUtcNow(), cancellationToken),
            value => Results.Ok(new { value.Id, value.Status }));

    internal static async Task<AdminMarketCloseResult> CloseMarketAsync(
        Guid marketId,
        Guid actorId,
        string reason,
        PredictionMarketDbContext db,
        IOrderCommandService commands,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var result = await new EfAdminMarketWorkflowService(db, commands)
            .CloseAsync(marketId, actorId, reason, clock.GetUtcNow(), cancellationToken);
        if (!result.IsSuccess)
            throw new DomainException(result.Failure!.Detail ?? result.Failure.Error);
        return result.Value!;
    }

    internal static IResult ToHttpResult<T>(AdminWorkflowResult<T> result, Func<T, IResult> onSuccess) =>
        result.Failure is { } failure ? ToHttpFailure(failure) : onSuccess(result.Value!);

    internal static IResult ToHttpFailure(AdminWorkflowFailure failure)
    {
        if (failure.StatusCode == 404) return Results.NotFound();
        if (failure.ExpectedResolutionAt is { } expectedResolutionAt)
            return Results.Conflict(new { error = failure.Error, expectedResolutionAt });
        object body = failure.Detail is null
            ? new { error = failure.Error }
            : new { error = failure.Error, detail = failure.Detail };
        return failure.StatusCode switch
        {
            400 => Results.BadRequest(body),
            409 => Results.Conflict(body),
            _ => Results.Json(body, statusCode: failure.StatusCode)
        };
    }

    private sealed class UnusedOrderCommands : IOrderCommandService
    {
        public static readonly UnusedOrderCommands Instance = new();
        public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Orders are not used by this admin command.");
        public Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Orders are not used by this admin command.");
        public Task<CancelOrderResult?> ExpireAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Orders are not used by this admin command.");
    }
}

public sealed record CategoryRequest(string Slug, string Title, int SortOrder = 0, bool IsActive = true);
public sealed record EventRequest(Guid CategoryId, string Slug, string Title, string? Description, string? ImageUrl, DateTimeOffset? StartsAt);
public sealed record OutcomeRequest(string Slug, string Title, int InitialProbabilityBps, int SortOrder);
public sealed record MarketRequest(Guid EventId, string Slug, string Title, string Rules, MarketTemplate Template, DateTimeOffset OpensAt,
    DateTimeOffset ClosesAt, IReadOnlyList<OutcomeRequest> Outcomes, string? SourceSymbol, string? SourceInterval);
public sealed record ResolutionPreviewRequest(Guid? WinningOutcomeId, bool Void, string EvidenceJson, string? SourceUrl);
public sealed record AdminActionRequest(string Reason);
public sealed record MarketMakerConfigRequest(Guid SystemAccountId, bool Enabled, int SpreadAtoms = 200, int Levels = 3,
    int LevelSpacingAtoms = 100, long QuoteSize = 10, long MaxCashBudgetAtoms = 10_000_000, long MaxInventoryPerOutcome = 1_000);
public sealed record KillSwitchRequest(bool Active);
public sealed record NaturalActivationRequest(bool IsActive, string Reason);
