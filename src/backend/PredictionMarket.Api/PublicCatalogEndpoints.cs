using PredictionMarket.Infrastructure.Markets;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public static class PublicCatalogEndpoints
{
    public static IEndpointRouteBuilder MapPublicCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var catalog = endpoints.MapGroup("/api/catalog").WithTags("Catalog");
        // The catalog is shared, but each white label shows only what it allows (ADR 0004). Lists are filtered for
        // the requested white label; a market reached by its ID stays readable so a holder can always exit.
        catalog.MapGet("/categories", async (HttpContext context, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            if (!await WhiteLabelContext.AcceptsVisitorsAsync(db, WhiteLabelContext.Effective(context), ct)) return Results.NotFound();
            var hidden = WhiteLabelContext.HiddenCategoryIds(db, WhiteLabelContext.Effective(context));
            return Results.Ok(await db.Categories.AsNoTracking().Where(x => x.IsActive && !hidden.Contains(x.Id))
                .OrderBy(x => x.SortOrder).ThenBy(x => x.Title).Select(x => new { x.Id, x.Slug, x.Title }).ToListAsync(ct));
        });
        catalog.MapGet("/events", async (Guid? categoryId, HttpContext context, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            if (!await WhiteLabelContext.AcceptsVisitorsAsync(db, WhiteLabelContext.Effective(context), ct)) return Results.NotFound();
            var hiddenEvents = MarketCatalogVisibility.HiddenEventIds(db, WhiteLabelContext.Effective(context));
            var query = db.Events.AsNoTracking().Where(x => !hiddenEvents.Contains(x.Id));
            if (categoryId.HasValue) query = query.Where(x => x.CategoryId == categoryId.Value);

            var discoverableStatuses = new[]
            {
                MarketStatus.Scheduled,
                MarketStatus.Open,
                MarketStatus.Suspended,
                MarketStatus.Closing,
                MarketStatus.Closed,
                MarketStatus.Resolving,
                MarketStatus.Settling
            };
            var activeEventIds = await query
                .Where(x => db.Markets.Any(market => market.EventId == x.Id && discoverableStatuses.Contains(market.Status)))
                .OrderByDescending(x => x.CreatedAt)
                .Select(x => x.Id)
                .Take(500)
                .ToListAsync(ct);
            var recentEventIds = await query.OrderByDescending(x => x.CreatedAt)
                .Select(x => x.Id)
                .Take(100)
                .ToListAsync(ct);
            var eventIds = activeEventIds.Concat(recentEventIds).Distinct().ToArray();
            // marketCount travels with the grouping so a client can decide between an event card and a market card
            // without a second request. A grouped event with a single market is still shown as that market.
            return Results.Ok(await query.Where(x => eventIds.Contains(x.Id)).OrderByDescending(x => x.CreatedAt)
                .Select(x => new
                {
                    x.Id,
                    x.CategoryId,
                    x.Slug,
                    x.Title,
                    x.Description,
                    x.ImageUrl,
                    x.StartsAt,
                    x.Grouping,
                    x.SeriesKey,
                    MarketCount = db.Markets.Count(market => market.EventId == x.Id && market.Status != MarketStatus.Draft)
                }).ToListAsync(ct));
        });
        endpoints.MapGet("/api/home", async (HttpContext context, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var whiteLabelId = WhiteLabelContext.Effective(context);
            if (!await WhiteLabelContext.AcceptsVisitorsAsync(db, WhiteLabelContext.Effective(context), ct)) return Results.NotFound();
            var hiddenCategories = WhiteLabelContext.HiddenCategoryIds(db, whiteLabelId);
            var hiddenEvents = MarketCatalogVisibility.HiddenEventIds(db, whiteLabelId);
            var categories = await db.Categories.AsNoTracking().Where(x => x.IsActive && !hiddenCategories.Contains(x.Id)).OrderBy(x => x.SortOrder).Take(10).Select(x => new { x.Id, x.Slug, x.Title }).ToListAsync(ct);
            var markets = await db.Markets.AsNoTracking().Where(x => x.Status == MarketStatus.Open && !hiddenEvents.Contains(x.EventId)).OrderBy(x => x.ClosesAt).Take(12)
                .Select(x => new { x.Id, x.EventId, x.Slug, x.Title, x.Template, x.ClosesAt, x.BookVersion }).ToListAsync(ct);
            return Results.Ok(new { Categories = categories, FeaturedMarkets = markets });
        }).WithTags("Home");
        return endpoints;
    }
}
