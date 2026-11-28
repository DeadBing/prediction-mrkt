using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

internal static class TradingFeeTestModel
{
    // The previous API wrote orders without the nullable placement status during a rolling upgrade.
    public static PredictionMarketDbContext OpenPreReceiptWriter(PredictionMarketDbContext db) =>
        new(new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(db.Database.GetConnectionString())
            .ReplaceService<IModelCustomizer, PreReceiptModel>().Options);

    private sealed class PreReceiptModel(ModelCustomizerDependencies dependencies) : ModelCustomizer(dependencies)
    {
        public override void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            base.Customize(modelBuilder, context);
            modelBuilder.Entity<Order>().Ignore(x => x.PlacementStatus);
        }
    }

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
        model.Entity<Order>().Ignore(x => x.PlacementStatus);
        model.Entity<Order>().Ignore(x => x.FeeProfileId); model.Entity<Order>().Ignore(x => x.FeeProfileRevision);
        model.Entity<Order>().Ignore(x => x.FeeModel); model.Entity<Order>().Ignore(x => x.SnapshotTakerFeeRate);
        model.Entity<Order>().Ignore(x => x.SnapshotMakerFeeRate);
        model.Entity<Fill>().Ignore(x => x.FeeProfileId); model.Entity<Fill>().Ignore(x => x.FeeProfileRevision);
        model.Entity<Fill>().Ignore(x => x.MakerFeeRate); model.Entity<Fill>().Ignore(x => x.TakerFeeRate);
        model.Entity<Fill>().Ignore(x => x.BuyerFeeAtoms); model.Entity<Fill>().Ignore(x => x.SellerFeeAtoms);
        model.Entity<Fill>().Ignore(x => x.BuyerFeeProfileId); model.Entity<Fill>().Ignore(x => x.BuyerFeeProfileRevision);
        model.Entity<Fill>().Ignore(x => x.BuyerFeeModel); model.Entity<Fill>().Ignore(x => x.BuyerAppliedFeeRate);
        model.Entity<Fill>().Ignore(x => x.SellerFeeProfileId); model.Entity<Fill>().Ignore(x => x.SellerFeeProfileRevision);
        model.Entity<Fill>().Ignore(x => x.SellerFeeModel); model.Entity<Fill>().Ignore(x => x.SellerAppliedFeeRate);
    }
}
