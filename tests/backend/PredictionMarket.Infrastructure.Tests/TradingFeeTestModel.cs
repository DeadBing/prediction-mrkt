using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

internal static class TradingFeeTestModel
{
    public static async Task UseZeroFeesAsync(PredictionMarketDbContext db, DateTimeOffset now)
    {
        // Historical matching/lock tests explicitly retain their zero-fee economic fixtures.
        var settings = await db.TradingFeeSettings.SingleOrDefaultAsync() ?? TradingFeeSettings.Create();
        var current = await db.TradingFeeProfiles.SingleOrDefaultAsync(x => x.Id == settings.ProfileId);
        if (current is { TakerFeeRate: 0, MakerFeeRate: 0 }) return;
        var revision = checked(settings.Revision + 1);
        var profile = TradingFeeProfile.Create(null, revision, 0m, 0m, null, now);
        db.TradingFeeProfiles.Add(profile);
        if (db.Entry(settings).State == EntityState.Detached) db.TradingFeeSettings.Add(settings);
        settings.Update(profile.Id, revision);
    }

    public static void IgnoreFees(ModelBuilder model)
    {
        model.Ignore<TradingFeeProfile>(); model.Ignore<TradingFeeSettings>(); model.Ignore<TradingFeeCategorySettings>();
        model.Entity<Order>().Ignore(x => x.ReservedAtoms);
        model.Entity<Fill>().Ignore(x => x.FeeProfileId); model.Entity<Fill>().Ignore(x => x.FeeProfileRevision);
        model.Entity<Fill>().Ignore(x => x.MakerFeeRate); model.Entity<Fill>().Ignore(x => x.TakerFeeRate);
        model.Entity<Fill>().Ignore(x => x.BuyerFeeAtoms); model.Entity<Fill>().Ignore(x => x.SellerFeeAtoms);
    }
}
