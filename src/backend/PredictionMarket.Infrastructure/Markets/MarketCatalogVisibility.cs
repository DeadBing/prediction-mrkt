using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Markets;

public static class MarketCatalogVisibility
{
    /// <summary>
    /// Events hidden on a white label: its whole catalog when the platform switched markets off, otherwise events in
    /// a hidden category and explicitly hidden events. A missing access row means visible.
    /// </summary>
    public static IQueryable<Guid> HiddenEventIds(PredictionMarketDbContext db, Guid whiteLabelId)
    {
        var marketsOff = db.WhiteLabels.Any(x => x.Id == whiteLabelId && !x.MarketsEnabled);
        var hiddenCategories = db.WhiteLabelCategoryAccess
            .Where(x => x.WhiteLabelId == whiteLabelId && !(x.AllowedByPlatform && x.EnabledByTenant)).Select(x => x.CategoryId);
        var hiddenEvents = db.WhiteLabelEventAccess
            .Where(x => x.WhiteLabelId == whiteLabelId && !(x.AllowedByPlatform && x.EnabledByTenant)).Select(x => x.EventId);
        return db.Events.Where(x => marketsOff || hiddenCategories.Contains(x.CategoryId) || hiddenEvents.Contains(x.Id))
            .Select(x => x.Id);
    }
}
