using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public static class PublicCatalogEndpoints
{
    public static IEndpointRouteBuilder MapPublicCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var catalog = endpoints.MapGroup("/api/catalog").WithTags("Catalog");
        catalog.MapGet("/categories", async (PredictionMarketDbContext db, CancellationToken ct) => Results.Ok(
            await db.Categories.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.SortOrder).ThenBy(x => x.Title)
                .Select(x => new
                {
                    x.Id,
                    x.Slug,
                    x.Title,
                    Subcategories = db.Subcategories.AsNoTracking()
                        .Where(subcategory => subcategory.CategoryId == x.Id && subcategory.IsActive)
                        .OrderBy(subcategory => subcategory.SortOrder).ThenBy(subcategory => subcategory.Title)
                        .Select(subcategory => new { subcategory.Id, subcategory.Slug, subcategory.Title })
                        .ToList()
                }).ToListAsync(ct)));
        catalog.MapGet("/events", async (Guid? categoryId, Guid? subcategoryId, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var query = db.Events.AsNoTracking().AsQueryable();
            if (categoryId.HasValue) query = query.Where(x => x.CategoryId == categoryId.Value);
            if (subcategoryId.HasValue) query = query.Where(x => x.SubcategoryId == subcategoryId.Value);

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
                    x.SubcategoryId,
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
        endpoints.MapGet("/api/home", async (PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var categories = await db.Categories.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.SortOrder).Take(10).Select(x => new { x.Id, x.Slug, x.Title }).ToListAsync(ct);
            var markets = await db.Markets.AsNoTracking().Where(x => x.Status == MarketStatus.Open).OrderBy(x => x.ClosesAt).Take(12)
                .Select(x => new { x.Id, x.EventId, x.Slug, x.Title, x.Template, x.ClosesAt, x.BookVersion }).ToListAsync(ct);
            return Results.Ok(new { Categories = categories, FeaturedMarkets = markets });
        }).WithTags("Home");
        return endpoints;
    }
}
