using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;
using System.Text.Json;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Api;

public static class AdminEndpoints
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
            FairValueValidUntil = market.Template == MarketTemplate.ManualBinary ? fairValue?.ValidUntil : null
        });
    }

    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/admin").WithTags("Admin").RequireAuthorization(AuthPolicies.Admin);

        admin.MapPost("/categories", async (CategoryRequest request, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var created = await CreateCategoryAsync(request, db, ct);
            return created.Result ?? Results.Created($"/api/catalog/categories/{created.Category!.Id}", new
            {
                created.Category.Id,
                created.Category.Slug,
                created.Category.Title,
                SubcategoryId = created.Subcategory?.Id
            });
        }).RequireAntiforgery();
        admin.MapPut("/categories/{id:guid}", async (Guid id, CategoryRequest request, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var category = await db.Categories.FindAsync([id], ct); if (category is null) return Results.NotFound();
            category.Update(request.Title, request.SortOrder, request.IsActive); await db.SaveChangesAsync(ct); return Results.NoContent();
        }).RequireAntiforgery();
        admin.MapPost("/categories/{id:guid}/subcategories", async (Guid id, SubcategoryRequest request, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var created = await CreateSubcategoryAsync(id, request, db, ct);
            return created.Result ?? Results.Created($"/api/admin/categories/{id}/subcategories/{created.Subcategory!.Id}", new
            {
                created.Subcategory.Id,
                created.Subcategory.Slug,
                created.Subcategory.Title
            });
        }).RequireAntiforgery();
        admin.MapPut("/categories/{id:guid}/subcategories/{subcategoryId:guid}", async (Guid id, Guid subcategoryId, SubcategoryRequest request, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var subcategory = await db.Subcategories.SingleOrDefaultAsync(x => x.Id == subcategoryId && x.CategoryId == id, ct);
            if (subcategory is null) return Results.NotFound();
            subcategory.Update(request.Title, request.SortOrder, request.IsActive);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAntiforgery();

        admin.MapPost("/events", async (EventRequest request, PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var catalog = await ValidateEventCatalogAsync(request.CategoryId, request.SubcategoryId, db, ct);
            if (catalog.Result is not null) return catalog.Result;
            var predictionEvent = PredictionEvent.Create(request.CategoryId, request.Slug, request.Title, request.Description, clock.GetUtcNow(), request.SubcategoryId);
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
            var footballGuard = GuardFootballMatchCreation(request.Template);
            if (footballGuard is not null) return footballGuard;
            var now = clock.GetUtcNow();
            var market = Market.Create(request.EventId, request.Slug, request.Title, request.Rules, request.Template, request.OpensAt, request.ClosesAt, now);
            foreach (var outcome in request.Outcomes.OrderBy(x => x.SortOrder)) market.AddOutcome(outcome.Slug, outcome.Title, outcome.InitialProbabilityBps, outcome.SortOrder);
            if (request.Template == MarketTemplate.PriceDirection) market.ConfigureBinance(request.SourceSymbol ?? throw new DomainException("Source symbol is required."), request.SourceInterval ?? "1h");
            db.Markets.Add(market); await db.SaveChangesAsync(ct); return Results.Created($"/api/markets/{market.Id}", new { market.Id, market.Status });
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

            var market = await db.Markets.Include(x => x.Outcomes).SingleAsync(x => x.Id == id, ct);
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
            await db.SaveChangesAsync(ct); return Results.Ok(new { market.Id, market.Status });
        }).RequireAntiforgery();

        admin.MapPost("/markets/{id:guid}/resolution-preview", async (Guid id, ResolutionPreviewRequest request, PredictionMarketDbContext db,
            System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock, CancellationToken ct) =>
        {
            return await PreviewResolutionAsync(id, request, db, principal.GetUserId(), clock.GetUtcNow(), ct);
        }).RequireAntiforgery();

        admin.MapPost("/resolutions/{id:guid}/confirm", async (Guid id, PredictionMarketDbContext db,
            System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock, CancellationToken ct) =>
        {
            return await ConfirmResolutionAsync(id, db, principal.GetUserId(), clock.GetUtcNow(), ct);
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
        admin.MapGet("/markets/{id:guid}/market-maker", GetMarketMakerAsync);
        admin.MapGet("/markets/{id:guid}/market-maker/capital", async (Guid id, HttpContext context,
            PredictionMarketDbContext db, IMarketMakerCapitalService service, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return await db.Markets.AnyAsync(x => x.Id == id, ct) ? Results.Ok(await service.GetAsync(id, ct)) : Results.NotFound();
        });
        admin.MapPost("/markets/{id:guid}/market-maker/capital/proposals", async (Guid id, MarketMakerCapitalRequest request,
            System.Security.Claims.ClaimsPrincipal principal, IMarketMakerCapitalService service, CancellationToken ct) =>
            Results.Ok(await service.ProposeAsync(id, principal.GetUserId(), request, ct))).RequireAntiforgery();
        admin.MapPost("/markets/{id:guid}/market-maker/capital/proposals/{proposalId:guid}/confirm", async (Guid id, Guid proposalId,
            System.Security.Claims.ClaimsPrincipal principal, IMarketMakerCapitalService service, CancellationToken ct) =>
            Results.Ok(await service.ConfirmAsync(id, proposalId, principal.GetUserId(), ct))).RequireAntiforgery();
        admin.MapPut("/markets/{id:guid}/market-maker", async (Guid id, MarketMakerConfiguration request, PredictionMarketDbContext db,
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
        }).RequireAntiforgery();
        admin.MapPost("/markets/{id:guid}/market-maker/kill-switch", async (Guid id, KillSwitchRequest request,
            IMarketMakerService service, IConfiguration configuration, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct) =>
        {
            if (!request.Active && !MarketMakerRuntimeOptions.Read(configuration).Enabled)
                return Results.Conflict(new { error = "market_maker_runtime_disabled" });
            return await service.SetKillSwitchAsync(id, request.Active, principal.GetUserId(), request.Reason, ct) is { } result
                ? Results.Ok(result) : Results.NotFound();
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

    internal static async Task<CatalogWriteResult<Category>> CreateCategoryAsync(
        CategoryRequest request,
        PredictionMarketDbContext db,
        CancellationToken cancellationToken)
    {
        var slug = ResolveCatalogSlug(request.Slug, request.Title);
        if (await db.Categories.AnyAsync(row => row.Slug == slug, cancellationToken))
            return new(Results.Conflict(new { error = "category_slug_taken" }), null, null);
        var category = string.IsNullOrWhiteSpace(request.Slug)
            ? Category.CreateFromTitle(request.Title)
            : Category.Create(slug, request.Title);
        category.Update(request.Title, request.SortOrder, request.IsActive);
        db.Categories.Add(category);
        Subcategory? subcategory = null;
        var subcategoryTitle = request.SubcategoryTitle?.Trim();
        if (!string.IsNullOrEmpty(subcategoryTitle))
        {
            var subcategorySlug = ResolveCatalogSlug(request.SubcategorySlug, subcategoryTitle);
            subcategory = string.IsNullOrWhiteSpace(request.SubcategorySlug)
                ? Subcategory.CreateFromTitle(category.Id, subcategoryTitle)
                : Subcategory.Create(category.Id, subcategorySlug, subcategoryTitle);
            db.Subcategories.Add(subcategory);
        }

        var conflict = await TrySaveCatalogAsync(db, cancellationToken);
        return conflict is not null ? new(conflict, null, null) : new(null, category, subcategory);
    }

    internal static async Task<CatalogWriteResult<Subcategory>> CreateSubcategoryAsync(
        Guid categoryId,
        SubcategoryRequest request,
        PredictionMarketDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await db.Categories.AnyAsync(row => row.Id == categoryId, cancellationToken))
            return new(Results.BadRequest(new { error = "category_not_found" }), null, null);
        var slug = ResolveCatalogSlug(request.Slug, request.Title);
        if (await db.Subcategories.AnyAsync(row => row.CategoryId == categoryId && row.Slug == slug, cancellationToken))
            return new(Results.Conflict(new { error = "subcategory_slug_taken" }), null, null);
        var subcategory = string.IsNullOrWhiteSpace(request.Slug)
            ? Subcategory.CreateFromTitle(categoryId, request.Title)
            : Subcategory.Create(categoryId, slug, request.Title);
        subcategory.Update(request.Title, request.SortOrder, request.IsActive);
        db.Subcategories.Add(subcategory);
        var conflict = await TrySaveCatalogAsync(db, cancellationToken);
        return conflict is not null ? new(conflict, null, null) : new(null, subcategory, subcategory);
    }

    internal static async Task<(IResult? Result, Category? Category, Subcategory? Subcategory)> ValidateEventCatalogAsync(
        Guid categoryId,
        Guid? subcategoryId,
        PredictionMarketDbContext db,
        CancellationToken cancellationToken)
    {
        var category = await db.Categories.AsNoTracking().SingleOrDefaultAsync(row => row.Id == categoryId, cancellationToken);
        if (category is null) return (Results.BadRequest(new { error = "category_not_found" }), null, null);
        if (!category.IsActive) return (Results.BadRequest(new { error = "category_inactive" }), category, null);
        if (subcategoryId is null) return (null, category, null);
        var subcategory = await db.Subcategories.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == subcategoryId.Value, cancellationToken);
        if (subcategory is null) return (Results.BadRequest(new { error = "subcategory_not_found" }), category, null);
        if (subcategory.CategoryId != categoryId) return (Results.BadRequest(new { error = "subcategory_category_mismatch" }), category, subcategory);
        if (!subcategory.IsActive) return (Results.BadRequest(new { error = "subcategory_inactive" }), category, subcategory);
        return (null, category, subcategory);
    }

    private static string ResolveCatalogSlug(string? slug, string title) =>
        string.IsNullOrWhiteSpace(slug) ? Category.SlugFromTitle(title) : Category.NormalizeSlug(slug);

    private static async Task<IResult?> TrySaveCatalogAsync(PredictionMarketDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (DbUpdateException error) when (CatalogUniqueViolationCode(error) is { } code)
        {
            return Results.Conflict(new { error = code });
        }
    }

    internal static string? CatalogUniqueViolationCode(DbUpdateException error) =>
        error.InnerException is PostgresException { SqlState: "23505" } violation
            ? violation.ConstraintName switch
            {
                "IX_categories_Slug" => "category_slug_taken",
                "IX_subcategories_CategoryId_Slug" => "subcategory_slug_taken",
                _ => null
            }
            : null;

    internal static IResult? GuardEconomicReleaseCreation(MarketTemplate template) =>
        template == MarketTemplate.EconomicRelease
            ? Results.Conflict(new
            {
                error = "economic_release_automation_only",
                detail = "Рынки экономического релиза создаются только автоматикой как целая группа из трёх вариантов."
            })
            : null;

    internal static IResult? GuardFootballMatchCreation(MarketTemplate template) =>
        template == MarketTemplate.FootballMatch
            ? Results.Conflict(new
            {
                error = "football_match_automation_only",
                detail = "Футбольные рынки создаются только автоматикой как целая группа из трёх исходов матча."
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
            detail = "Рынками футбольного матча можно управлять только целой группой из трёх исходов."
        });
    }

    internal static async Task<IResult> PreviewResolutionAsync(
        Guid marketId,
        ResolutionPreviewRequest request,
        PredictionMarketDbContext db,
        Guid proposingAdminId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var market = await db.Markets.Include(x => x.Outcomes)
            .SingleOrDefaultAsync(x => x.Id == marketId, cancellationToken);
        if (market is null) return Results.NotFound();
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
                detail = "Футбольный рынок разрешается только автоматикой целой группой из трёх исходов."
            });
        var naturalResolutionGuard = await GuardNaturalMarketResolutionAsync(marketId, db, cancellationToken);
        if (naturalResolutionGuard is not null) return naturalResolutionGuard;
        if (await db.MarketResolutions.AnyAsync(x => x.MarketId == marketId, cancellationToken))
            return Results.Conflict(new { error = "resolution_already_exists" });
        if (!request.Void && (request.WinningOutcomeId is null || market.Outcomes.All(x => x.Id != request.WinningOutcomeId)))
            return Results.BadRequest(new { error = "invalid_winner" });

        var resolution = MarketResolution.Propose(marketId, request.Void ? ResolutionMethod.Void : ResolutionMethod.Manual,
            request.Void ? null : request.WinningOutcomeId, proposingAdminId, request.EvidenceJson, request.SourceUrl, now);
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
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { resolution.Id, resolution.Status, resolution.Payouts });
    }

    internal static async Task<IResult> ConfirmResolutionAsync(
        Guid resolutionId,
        PredictionMarketDbContext db,
        Guid confirmingAdminId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var resolution = await db.MarketResolutions.Include(x => x.Payouts)
            .SingleOrDefaultAsync(x => x.Id == resolutionId, cancellationToken);
        if (resolution is null) return Results.NotFound();
        if (resolution.ProposedByUserId == confirmingAdminId)
            return Results.Conflict(new { error = "second_admin_required", detail = "Автор предварительного решения не может подтвердить его самостоятельно." });

        var market = await db.Markets.SingleAsync(x => x.Id == resolution.MarketId, cancellationToken);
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
                detail = "Футбольный рынок разрешается только автоматикой целой группой из трёх исходов."
            });
        // Guarded here too: a proposal that predates this rule must not be confirmable into a half-resolved occurrence.
        var naturalResolutionGuard = await GuardNaturalMarketResolutionAsync(market.Id, db, cancellationToken);
        if (naturalResolutionGuard is not null) return naturalResolutionGuard;

        resolution.Confirm(now);
        market.BeginResolving(now);
        db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.resolution-confirmed", market.Id,
            RealtimePayloadJson.Serialize(new { MarketId = market.Id, ResolutionId = resolution.Id, ConfirmedByUserId = confirmingAdminId }), now));
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.resolution-confirmed",
            JsonSerializer.Serialize(new { MarketId = market.Id, ResolutionId = resolution.Id, ActorUserId = confirmingAdminId, ProposedByUserId = resolution.ProposedByUserId }), now));
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { resolution.Id, ResolutionStatus = resolution.Status, MarketStatus = market.Status });
    }

    private static bool ExpectedResolutionIsPending(Market market, DateTimeOffset now, out DateTimeOffset? expectedResolutionAt)
    {
        expectedResolutionAt = market.ExpectedResolutionAt;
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
            market.ExpectedResolutionAt is { } expectedResolutionAt && transitionNow < expectedResolutionAt)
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

public sealed record CategoryRequest(
    string Title,
    string? Slug = null,
    string? SubcategoryTitle = null,
    string? SubcategorySlug = null,
    int SortOrder = 0,
    bool IsActive = true);
public sealed record SubcategoryRequest(string Title, string? Slug = null, int SortOrder = 0, bool IsActive = true);
public sealed record EventRequest(Guid CategoryId, string Slug, string Title, string? Description, string? ImageUrl, DateTimeOffset? StartsAt, Guid? SubcategoryId = null);
internal sealed record CatalogWriteResult<T>(IResult? Result, T? Category, Subcategory? Subcategory);
public sealed record OutcomeRequest(string Slug, string Title, int InitialProbabilityBps, int SortOrder);
public sealed record MarketRequest(Guid EventId, string Slug, string Title, string Rules, MarketTemplate Template, DateTimeOffset OpensAt,
    DateTimeOffset ClosesAt, IReadOnlyList<OutcomeRequest> Outcomes, string? SourceSymbol, string? SourceInterval);
public sealed record ResolutionPreviewRequest(Guid? WinningOutcomeId, bool Void, string EvidenceJson, string? SourceUrl);
public sealed record AdminActionRequest(string Reason);
public sealed record KillSwitchRequest(bool Active, string? Reason = null);
public sealed record NaturalActivationRequest(bool IsActive, string Reason);
