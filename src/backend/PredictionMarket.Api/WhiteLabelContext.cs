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
        if (value.Length == 0) return null;
        if (string.Equals(value, PlatformToken, StringComparison.OrdinalIgnoreCase)) return WhiteLabel.PlatformId;
        return Guid.TryParse(value, out var id) && id != Guid.Empty ? id : WhiteLabel.PlatformId;
    }

    /// <summary>The white label a public read is shown for; an unstated one is the platform.</summary>
    public static Guid Effective(HttpContext context) => Requested(context) ?? WhiteLabel.PlatformId;

    /// <summary>
    /// Whether people may register and sign in on a white label: it exists and is neither suspended nor switched off.
    /// A draft brand is reachable by its identifier and accepts registrations, exactly like its pages are shown.
    /// </summary>
    public static async Task<bool> AcceptsVisitorsAsync(PredictionMarketDbContext db, Guid whiteLabelId, CancellationToken ct)
    {
        if (whiteLabelId == WhiteLabel.PlatformId) return true;
        var state = await db.WhiteLabels.AsNoTracking().Where(x => x.Id == whiteLabelId)
            .Select(x => new { x.Status, x.DisabledAt }).SingleOrDefaultAsync(ct);
        return state is not null && !WhiteLabel.IsDeactivatedState(state.Status, state.DisabledAt);
    }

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

    public static IQueryable<Guid> HiddenCategoryIds(PredictionMarketDbContext db, Guid whiteLabelId)
    {
        var marketsOff = db.WhiteLabels.Any(x => x.Id == whiteLabelId && !x.MarketsEnabled);
        return db.Categories.Where(category => marketsOff || db.WhiteLabelCategoryAccess.Any(x => x.WhiteLabelId == whiteLabelId &&
            x.CategoryId == category.Id && !(x.AllowedByPlatform && x.EnabledByTenant))).Select(x => x.Id);
    }

    public static Task<bool> IsEventVisibleAsync(PredictionMarketDbContext db, Guid whiteLabelId, Guid eventId, CancellationToken ct) =>
        HiddenEventIds(db, whiteLabelId).AllAsync(x => x != eventId, ct);

    public static async Task<bool> IsMarketVisibleAsync(PredictionMarketDbContext db, Guid whiteLabelId, Guid marketId, CancellationToken ct)
    {
        var eventId = await db.Markets.AsNoTracking().Where(x => x.Id == marketId).Select(x => (Guid?)x.EventId).SingleOrDefaultAsync(ct);
        return eventId is not { } value || await IsEventVisibleAsync(db, whiteLabelId, value, ct);
    }

    /// <summary>Removes markets of hidden events from a catalog list, keeping order.</summary>
    public static async Task<IReadOnlyList<T>> FilterVisibleAsync<T>(PredictionMarketDbContext db, Guid whiteLabelId,
        IReadOnlyList<T> items, Func<T, Guid> eventIdOf, CancellationToken ct)
    {
        if (items.Count == 0) return items;
        var eventIds = items.Select(eventIdOf).Distinct().ToArray();
        var hidden = await HiddenEventIds(db, whiteLabelId).Where(x => eventIds.Contains(x)).ToListAsync(ct);
        if (hidden.Count == 0) return items;
        var hiddenSet = hidden.ToHashSet();
        return items.Where(x => !hiddenSet.Contains(eventIdOf(x))).ToArray();
    }

    internal static string BrandPath(Guid whiteLabelId, string path) =>
        whiteLabelId == WhiteLabel.PlatformId ? path : $"/white-labels/{whiteLabelId}{path}";

    internal static bool IsDeactivated(WhiteLabelStatus status, DateTimeOffset? disabledAt) =>
        WhiteLabel.IsDeactivatedState(status, disabledAt);
}
