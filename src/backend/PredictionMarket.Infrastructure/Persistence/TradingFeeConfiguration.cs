using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class TradingFeeProfileConfiguration : IEntityTypeConfiguration<TradingFeeProfile>
{
    public void Configure(EntityTypeBuilder<TradingFeeProfile> b)
    {
        b.ToTable("trading_fee_profiles", t => t.HasCheckConstraint("ck_trading_fee_profile_rates",
            "\"TakerFeeRate\" BETWEEN 0 AND 1 AND \"MakerFeeRate\" BETWEEN 0 AND 1"));
        b.HasKey(x => x.Id); b.Property(x => x.TakerFeeRate).HasPrecision(7, 6); b.Property(x => x.MakerFeeRate).HasPrecision(7, 6);
        b.Property(x => x.Model).HasConversion<string>().HasMaxLength(30).HasDefaultValue(TradingFeeModel.ProbabilityWeighted);
        b.HasIndex(x => new { x.Revision, x.CategoryId });
        b.HasOne<Category>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Market>().WithMany().HasForeignKey(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasData(TradingFeeProfile.Default());
    }
}
internal sealed class TradingFeeSettingsConfiguration : IEntityTypeConfiguration<TradingFeeSettings>
{
    public void Configure(EntityTypeBuilder<TradingFeeSettings> b)
    {
        b.ToTable("trading_fee_settings"); b.HasKey(x => x.Id);
        b.HasOne<TradingFeeProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Restrict);
        b.HasData(TradingFeeSettings.Create());
    }
}
internal sealed class TradingFeeCategorySettingsConfiguration : IEntityTypeConfiguration<TradingFeeCategorySettings>
{
    public void Configure(EntityTypeBuilder<TradingFeeCategorySettings> b)
    {
        b.ToTable("trading_fee_category_settings", t => t.HasCheckConstraint("ck_trading_fee_category_rates",
            "(\"TakerFeeRate\" IS NULL OR \"TakerFeeRate\" BETWEEN 0 AND 1) AND (\"MakerFeeRate\" IS NULL OR \"MakerFeeRate\" BETWEEN 0 AND 1)"));
        b.HasKey(x => x.CategoryId); b.Property(x => x.TakerFeeRate).HasPrecision(7, 6); b.Property(x => x.MakerFeeRate).HasPrecision(7, 6);
        b.HasOne<Category>().WithOne().HasForeignKey<TradingFeeCategorySettings>(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TradingFeeProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Restrict);
    }
}
