using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Trading;

namespace PredictionMarket.Infrastructure.Persistence;

public sealed class AutomaticTradingProfileConfiguration : IEntityTypeConfiguration<AutomaticTradingProfile>
{
    public void Configure(EntityTypeBuilder<AutomaticTradingProfile> b)
    {
        b.ToTable("automatic_trading_profiles", t => t.HasCheckConstraint("ck_automatic_market_costs",
            "\"OtherCostsAtoms\" BETWEEN 0 AND 9000000000000000 AND (\"Scope\" = 'Market' OR \"OtherCostsAtoms\" = 0)"));
        b.Property(x => x.OtherCostsAtoms).HasDefaultValue(0L); b.HasKey(x => x.ScopeKey);
        b.Property(x => x.ScopeKey).HasMaxLength(64); b.Property(x => x.Scope).HasMaxLength(16);
        b.Property(x => x.OverridesJson).HasColumnType("jsonb");
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.HasIndex(x => new { x.Scope, x.ScopeId }).IsUnique();
    }
}
public sealed class AutomaticTradingSettingsHistoryConfiguration : IEntityTypeConfiguration<AutomaticTradingSettingsHistory>
{
    public void Configure(EntityTypeBuilder<AutomaticTradingSettingsHistory> b)
    {
        b.ToTable("automatic_trading_settings_history"); b.HasKey(x => x.Id);
        b.Property(x => x.ScopeKey).HasMaxLength(64); b.Property(x => x.Reason).HasMaxLength(1000);
        b.Property(x => x.BeforeJson).HasColumnType("jsonb"); b.Property(x => x.AfterJson).HasColumnType("jsonb");
        b.HasIndex(x => new { x.Revision, x.CreatedAt });
    }
}
