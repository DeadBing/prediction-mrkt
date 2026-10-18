using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Trading;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class SystemTradingSettingsConfiguration : IEntityTypeConfiguration<SystemTradingSettings>
{
    public void Configure(EntityTypeBuilder<SystemTradingSettings> b)
    {
        b.ToTable("system_trading_settings", t => t.HasCheckConstraint("ck_system_trading_settings",
            "\"Id\" = 1 AND \"Mode\" IN ('EXCHANGE_ONLY', 'EXCHANGE_WITH_MM') AND \"Revision\" >= 0 AND \"QuoteLevels\" BETWEEN 1 AND 10 AND \"BaseQuoteSize\" BETWEEN 1 AND 1000000 AND (\"Mode\" = 'EXCHANGE_ONLY' OR \"RiskProfileId\" IS NOT NULL)"));
        b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Mode).HasMaxLength(32).IsRequired();
        b.Property(x => x.StopReason).HasMaxLength(500);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.HasOne<RiskProfile>().WithMany().HasForeignKey(x => x.RiskProfileId).OnDelete(DeleteBehavior.Restrict);
        b.HasData(new { Id = 1, Mode = SystemTradingSettings.ExchangeOnly, Revision = 0L,
            RiskProfileId = (Guid?)null, QuoteLevels = 3, BaseQuoteSize = 4L, StopReason = (string?)null,
            DailyPausedUntil = (DateTimeOffset?)null, UpdatedAt = DateTimeOffset.UnixEpoch });
    }
}

internal sealed class RiskProfileConfiguration : IEntityTypeConfiguration<RiskProfile>
{
    public void Configure(EntityTypeBuilder<RiskProfile> b)
    {
        var amounts = new[] { "CapitalAtoms", "GlobalRiskLimitAtoms", "EventRiskLimitAtoms", "DailyVolumeLimitAtoms",
            "MonthlyVolumeLimitAtoms", "MaxOrderSizeAtoms", "DailyStopLossAtoms", "MonthlyStopLossAtoms" };
        b.ToTable("risk_profiles", t =>
        {
            t.HasCheckConstraint("ck_risk_profile_amounts", "\"Version\" > 0 AND " +
                string.Join(" AND ", amounts.Select(x => $"(\"{x}\" IS NULL OR \"{x}\" BETWEEN 0 AND 9000000000000000)")));
            t.HasCheckConstraint("ck_risk_profile_global", "\"CategoryId\" IS NOT NULL OR (" +
                string.Join(" AND ", amounts.Select(x => $"\"{x}\" IS NOT NULL")) + ")");
        });
        b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.HasIndex(x => new { x.CategoryId, x.Version }).IsUnique();
        b.HasIndex(x => x.Version).IsUnique().HasFilter("\"CategoryId\" IS NULL");
        b.HasOne<Category>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PredictionMarket.Domain.Administration.AdminAccount>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MarketMakingCategorySettingsConfiguration : IEntityTypeConfiguration<MarketMakingCategorySettings>
{
    public void Configure(EntityTypeBuilder<MarketMakingCategorySettings> b)
    {
        b.ToTable("market_making_category_settings");
        b.HasKey(x => x.CategoryId); b.Property(x => x.CategoryId).ValueGeneratedNever();
        b.Property(x => x.StopReason).HasMaxLength(500);
        b.HasOne<Category>().WithOne().HasForeignKey<MarketMakingCategorySettings>(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RiskProfile>().WithMany().HasForeignKey(x => x.RiskProfileId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MarketMakingSettingsHistoryConfiguration : IEntityTypeConfiguration<MarketMakingSettingsHistory>
{
    public void Configure(EntityTypeBuilder<MarketMakingSettingsHistory> b)
    {
        b.ToTable("market_making_settings_history");
        b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.HasIndex(x => x.Revision).IsUnique();
        b.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        b.Property(x => x.BeforeJson).IsRequired(); b.Property(x => x.AfterJson).IsRequired();
        b.HasOne<PredictionMarket.Domain.Administration.AdminAccount>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
    }
}
