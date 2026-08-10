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
                .Select(x => new { x.Id, x.Slug, x.Title }).ToListAsync(ct)));
        catalog.MapGet("/events", async (Guid? categoryId, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var query = db.Events.AsNoTracking().AsQueryable();
            if (categoryId.HasValue) query = query.Where(x => x.CategoryId == categoryId.Value);
            return Results.Ok(await query.OrderByDescending(x => x.CreatedAt).Take(100)
                .Select(x => new { x.Id, x.CategoryId, x.Slug, x.Title, x.Description, x.ImageUrl, x.StartsAt }).ToListAsync(ct));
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
