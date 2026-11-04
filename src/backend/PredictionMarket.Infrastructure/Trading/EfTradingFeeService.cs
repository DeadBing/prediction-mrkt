using PredictionMarket.Infrastructure.Administration;
using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed class EfTradingFeeService(PredictionMarketDbContext db, TimeProvider clock) : ITradingFeeService
{
    public async Task<TradingFeeSettingsDto> GetSettingsAsync(Guid actorId, CancellationToken cancellationToken = default)
    {
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken) : null;
        var result = await SettingsAsync(actorId, cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<TradingFeeSettingsDto> UpdateSettingsAsync(Guid actorId, TradingFeeSettingsRequest request, CancellationToken cancellationToken = default)
    {
        TradingFeeCalculator.ValidateRate(request.TakerFeeRate); TradingFeeCalculator.ValidateRate(request.MakerFeeRate);
        if (request.Categories is null || request.Categories.Select(x => x.CategoryId).Distinct().Count() != request.Categories.Count)
            throw new DomainException("trading_fee_category_invalid");
        foreach (var category in request.Categories)
        {
            if (category.TakerFeeRate.HasValue) TradingFeeCalculator.ValidateRate(category.TakerFeeRate.Value);
            if (category.MakerFeeRate.HasValue) TradingFeeCalculator.ValidateRate(category.MakerFeeRate.Value);
        }
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        // This existing gate serializes fee changes with all financial commands without a second lock namespace.
        await PlatformSafetyGate.AcquireExclusiveAsync(db, cancellationToken);
        db.ChangeTracker.Clear();
        if (!await AdminActors.IsActiveSuperAdminAsync(db, actorId, cancellationToken))
            throw new DomainException("trading_fee_super_admin_required");
        var settings = await db.TradingFeeSettings.SingleOrDefaultAsync(cancellationToken) ?? TradingFeeSettings.Create();
        if (settings.Revision != request.ExpectedRevision) throw new DomainException("trading_fee_settings_revision_conflict");
        var categories = await db.Categories.AsNoTracking().ToArrayAsync(cancellationToken);
        if (request.Categories.Any(x => !categories.Any(c => c.Id == x.CategoryId))) throw new DomainException("trading_fee_category_invalid");
        var before = await SettingsAsync(actorId, cancellationToken);
        var now = clock.GetUtcNow(); var revision = checked(settings.Revision + 1);
        var global = TradingFeeProfile.Create(null, revision, request.TakerFeeRate, request.MakerFeeRate, actorId, now);
        db.TradingFeeProfiles.Add(global);
        if (db.Entry(settings).State == EntityState.Detached) db.TradingFeeSettings.Add(settings);
        settings.Update(global.Id, revision);
        var existing = await db.TradingFeeCategorySettings.ToDictionaryAsync(x => x.CategoryId, cancellationToken);
        foreach (var category in categories)
        {
            var input = request.Categories.SingleOrDefault(x => x.CategoryId == category.Id)
                ?? new TradingFeeCategoryRequest(category.Id, null, null);
            var profile = TradingFeeProfile.Create(category.Id, revision, input.TakerFeeRate ?? request.TakerFeeRate,
                input.MakerFeeRate ?? request.MakerFeeRate, actorId, now);
            db.TradingFeeProfiles.Add(profile);
            if (!existing.TryGetValue(category.Id, out var row))
            {
                row = TradingFeeCategorySettings.Create(category.Id); db.TradingFeeCategorySettings.Add(row);
            }
            row.Update(input.TakerFeeRate, input.MakerFeeRate, profile.Id);
        }
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.trading-fee-settings", JsonSerializer.Serialize(new
        { actorId, revision, before, after = request, timestamp = now }, new JsonSerializerOptions(JsonSerializerDefaults.Web)), now));
        await db.SaveChangesAsync(cancellationToken);
        var result = await SettingsAsync(actorId, cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<TradingFeeSettingsDto> SettingsAsync(Guid actorId, CancellationToken ct)
    {
        var global = await GlobalAsync(db, ct);
        var categories = await (from category in db.Categories.AsNoTracking()
            join setting in db.TradingFeeCategorySettings.AsNoTracking() on category.Id equals setting.CategoryId into settings
            from setting in settings.DefaultIfEmpty()
            orderby category.SortOrder, category.Title
            select new TradingFeeCategoryDto(category.Id, category.Slug, category.Title,
                setting == null ? null : setting.TakerFeeRate, setting == null ? null : setting.MakerFeeRate,
                setting == null ? global.TakerFeeRate : setting.TakerFeeRate ?? global.TakerFeeRate,
                setting == null ? global.MakerFeeRate : setting.MakerFeeRate ?? global.MakerFeeRate)).ToArrayAsync(ct);
        var canEdit = await AdminActors.IsActiveSuperAdminAsync(db, actorId, ct);
        return new(global.Revision, global.TakerFeeRate, global.MakerFeeRate, canEdit, clock.GetUtcNow(), categories);
    }

    internal static async Task<TradingFeeProfile> GlobalAsync(PredictionMarketDbContext db, CancellationToken ct)
    {
        var profile = await (from settings in db.TradingFeeSettings.AsNoTracking()
            join row in db.TradingFeeProfiles.AsNoTracking() on settings.ProfileId equals row.Id select row).SingleOrDefaultAsync(ct);
        return profile ?? TradingFeeProfile.Default();
    }
    internal static async Task<TradingFeeProfile> ProfileAsync(PredictionMarketDbContext db, Guid marketId, CancellationToken ct)
    {
        var policy = await AutomaticMarketPolicy.LoadAsync(db, marketId, ct);
        if (policy.IsConfigured && policy.Options.TradingMode != "ClassicMm")
            return TradingFeeProfile.ForExecutedNotional(marketId, policy.Revision,
                policy.Options.FeeEnabled ? policy.Options.TradingFeeRate : 0);
        return await LegacyProfileAsync(db, marketId, ct);
    }

    internal static async Task EnsurePersistedAsync(PredictionMarketDbContext db, TradingFeeProfile profile, CancellationToken ct)
    {
        // Caller holds the market transaction lock. Replays use the saved profile, not current settings.
        if (!db.TradingFeeProfiles.Local.Any(x => x.Id == profile.Id) &&
            !await db.TradingFeeProfiles.AnyAsync(x => x.Id == profile.Id, ct)) db.TradingFeeProfiles.Add(profile);
    }

    internal static TradingFeeProfileDto ToDto(TradingFeeProfile profile) =>
        new(profile.Id, profile.Revision, profile.TakerFeeRate, profile.MakerFeeRate, profile.Model.ToString(),
            profile.Model == TradingFeeModel.ExecutedNotional ? profile.TakerFeeRate : null);

    internal static async Task<TradingFeeProfile> LegacyProfileAsync(PredictionMarketDbContext db, Guid marketId, CancellationToken ct)
    {
        var profile = await (from market in db.Markets.AsNoTracking()
            join occurrence in db.Events.AsNoTracking() on market.EventId equals occurrence.Id
            join setting in db.TradingFeeCategorySettings.AsNoTracking() on occurrence.CategoryId equals setting.CategoryId
            join row in db.TradingFeeProfiles.AsNoTracking() on setting.ProfileId equals row.Id
            where market.Id == marketId select row).SingleOrDefaultAsync(ct);
        return profile ?? await GlobalAsync(db, ct);
    }
    public async Task<TradingFeeProfileDto?> GetMarketProfileAsync(Guid marketId, CancellationToken cancellationToken = default)
    {
        if (!await db.Markets.AsNoTracking().AnyAsync(x => x.Id == marketId, cancellationToken)) return null;
        var profile = await ProfileAsync(db, marketId, cancellationToken);
        return ToDto(profile);
    }

    public async Task<TradingFeeRevenueDto> GetRevenueAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow(); var today = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);
        var month = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var query = from fill in db.Fills.AsNoTracking()
            join market in db.Markets.AsNoTracking() on fill.MarketId equals market.Id
            join occurrence in db.Events.AsNoTracking() on market.EventId equals occurrence.Id
            join category in db.Categories.AsNoTracking() on occurrence.CategoryId equals category.Id
            where fill.CreatedAt <= now select new { fill.CreatedAt, Revenue = fill.BuyerFeeAtoms + fill.SellerFeeAtoms,
                fill.GrossAtoms, CategoryId = category.Id, category.Title };
        var rows = await query.GroupBy(x => new { x.CategoryId, x.Title }).Select(group => new
        {
            group.Key.CategoryId, group.Key.Title, Revenue = group.Sum(x => x.Revenue), Volume = group.Sum(x => x.GrossAtoms),
            Today = group.Sum(x => x.CreatedAt >= today ? x.Revenue : 0), Month = group.Sum(x => x.CreatedAt >= month ? x.Revenue : 0)
        }).ToArrayAsync(cancellationToken);
        var revenue = rows.Sum(x => x.Revenue); var volume = rows.Sum(x => x.Volume);
        return new(rows.Sum(x => x.Today), rows.Sum(x => x.Month), revenue, volume, volume == 0 ? 0 : revenue / (decimal)volume,
            now, today, month, rows.OrderByDescending(x => x.Revenue).Select(x => new TradingFeeCategoryRevenueDto(x.CategoryId,
                x.Title, x.Revenue, x.Volume, x.Volume == 0 ? 0 : x.Revenue / (decimal)x.Volume)).ToArray());
    }
}
