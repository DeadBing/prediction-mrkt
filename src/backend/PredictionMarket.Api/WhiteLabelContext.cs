using PredictionMarket.Infrastructure.Markets;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

/// <summary>
/// The white label a public request is made on (ADR 0004). The web adapters send the brand identifier from the
/// brand route, or <c>platform</c> on the platform routes; a custom-domain lookup will later produce the same ID.
/// <para>
/// The requested white label only selects the catalog, the leaderboard and the registration target. It never
/// grants access to data: an authenticated client's data is selected by the session, whose client belongs to one
/// white label, and a session of another white label is treated as anonymous on this request.
/// </para>
/// </summary>
public static class WhiteLabelContext
{
    public const string HeaderName = "X-Premarex-White-Label";
    public const string PlatformToken = "platform";

    /// <summary>The requested white label, or <c>null</c> when the caller did not state one.</summary>
    public static Guid? Requested(HttpContext context)
    {
        var value = context.Request.Headers[HeaderName].ToString().Trim();
        if (value.Length == 0 && context.Request.Path.StartsWithSegments("/hubs/market"))
        {
            value = context.Request.Query["whiteLabel"].ToString().Trim();
            if (value.Length == 0) return WhiteLabel.PlatformId;
        }
        if (value.Length == 0) return null;
        if (string.Equals(value, PlatformToken, StringComparison.OrdinalIgnoreCase)) return WhiteLabel.PlatformId;
        return Guid.TryParse(value, out var id) && id != Guid.Empty ? id : WhiteLabel.PlatformId;
    }

    /// <summary>The white label a public read is shown for; an unstated one is the platform.</summary>
    public static Guid Effective(HttpContext context) => Requested(context) ?? WhiteLabel.PlatformId;

    /// <summary>
    /// Determines public preview and existing-client access. Provisioning a new client additionally requires an active brand.
    /// </summary>
    public static async Task<bool> AcceptsVisitorsAsync(PredictionMarketDbContext db, Guid whiteLabelId, CancellationToken ct)
    {
        if (whiteLabelId == WhiteLabel.PlatformId) return true;
        var state = await db.WhiteLabels.AsNoTracking().Where(x => x.Id == whiteLabelId)
            .Select(x => new { x.Status, x.DisabledAt }).SingleOrDefaultAsync(ct);
        return state is not null && !WhiteLabel.IsDeactivatedState(state.Status, state.DisabledAt);
    }

    public static IQueryable<Guid> HiddenCategoryIds(PredictionMarketDbContext db, Guid whiteLabelId)
    {
        var marketsOff = db.WhiteLabels.Any(x => x.Id == whiteLabelId && !x.MarketsEnabled);
        return db.Categories.Where(category => marketsOff || db.WhiteLabelCategoryAccess.Any(x => x.WhiteLabelId == whiteLabelId &&
            x.CategoryId == category.Id && !(x.AllowedByPlatform && x.EnabledByTenant))).Select(x => x.Id);
    }

    public static Task<bool> IsEventVisibleAsync(PredictionMarketDbContext db, Guid whiteLabelId, Guid eventId, CancellationToken ct) =>
        MarketCatalogVisibility.HiddenEventIds(db, whiteLabelId).AllAsync(x => x != eventId, ct);

    public static async Task<bool> IsMarketVisibleAsync(PredictionMarketDbContext db, Guid whiteLabelId, Guid marketId, CancellationToken ct)
    {
        var eventId = await db.Markets.AsNoTracking().Where(x => x.Id == marketId).Select(x => (Guid?)x.EventId).SingleOrDefaultAsync(ct);
        return eventId is not { } value || await IsEventVisibleAsync(db, whiteLabelId, value, ct);
    }

    internal static string BrandPath(Guid whiteLabelId, string path) =>
        whiteLabelId == WhiteLabel.PlatformId ? path : $"/white-labels/{whiteLabelId}{path}";

    internal static bool IsDeactivated(WhiteLabelStatus status, DateTimeOffset? disabledAt) =>
        WhiteLabel.IsDeactivatedState(status, disabledAt);
}
