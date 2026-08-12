using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class ReferenceCandleConfigurationTests
{
    [Fact]
    public void Relational_model_allows_one_provider_candle_to_support_multiple_markets()
    {
        using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options);

        var candle = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(ReferenceCandle))!;
        var providerWindow = candle.GetIndexes().Single(index => index.Properties.Select(property => property.Name)
            .SequenceEqual([nameof(ReferenceCandle.Provider), nameof(ReferenceCandle.Symbol), nameof(ReferenceCandle.WindowStart)]));

        Assert.False(providerWindow.IsUnique);
    }

    [Fact]
    public void Non_unique_reference_candle_index_migration_is_registered()
    {
        using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options);

        Assert.Contains("20260812190000_AllowReferenceCandleReuse", db.Database.GetMigrations());
    }

    [Fact]
    public void Reference_candle_index_rollback_fails_closed_when_audited_windows_are_reused()
    {
        using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options);

        var script = db.GetService<IMigrator>().GenerateScript(
            "20260812190000_AllowReferenceCandleReuse",
            "20260812180000_HourlyStrikePriceAndLiveWindow");

        Assert.Contains("Cannot restore the unique reference-candle index", script, StringComparison.Ordinal);
        Assert.Contains("HAVING COUNT(*) > 1", script, StringComparison.Ordinal);
    }
}
