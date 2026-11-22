using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Trading;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class AutomaticMarketStateConfiguration : IEntityTypeConfiguration<AutomaticMarketState>
{
    public void Configure(EntityTypeBuilder<AutomaticMarketState> b)
    {
        b.ToTable("automatic_market_states", t =>
        {
            t.HasCheckConstraint("ck_automatic_state_parameters", "\"B\" > 0 AND \"InitialYesPriceBps\" BETWEEN 100 AND 9900 AND \"YesOutcomeId\" <> \"NoOutcomeId\"");
            t.HasCheckConstraint("ck_automatic_state_revision", "\"Revision\" >= 0");
        });
        b.HasKey(x => x.MarketId); b.Property(x => x.B).HasPrecision(18, 6);
        b.Property(x => x.Status).HasMaxLength(20); b.Property(x => x.StopReason).HasMaxLength(200);
        b.HasOne<Market>().WithOne().HasForeignKey<AutomaticMarketState>(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AutomaticExecutionRecordConfiguration : IEntityTypeConfiguration<AutomaticExecutionRecord>
{
    public void Configure(EntityTypeBuilder<AutomaticExecutionRecord> b)
    {
        b.ToTable("automatic_execution_records", t => t.HasCheckConstraint("ck_automatic_execution_amounts",
            "\"Quantity\" >= 0 AND \"GrossAtoms\" >= 0 AND \"FeeAtoms\" >= 0 AND \"RiskBeforeAtoms\" >= 0 AND \"RiskAfterAtoms\" >= 0"));
        b.HasKey(x => x.Id); b.Property(x => x.Side).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.LiquiditySource).HasMaxLength(20); b.Property(x => x.Reason).HasMaxLength(200);
        b.Property(x => x.MmStatus).HasMaxLength(20);
        b.HasIndex(x => new { x.MarketId, x.CreatedAt });
        b.HasIndex(x => new { x.AccountId, x.CreatedAt }); b.HasIndex(x => x.OrderId);
        b.HasIndex(x => new { x.OrderId, x.FillId }).IsUnique().AreNullsDistinct(false);
        b.HasOne<Order>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Fill>().WithMany().HasForeignKey(x => x.FillId).OnDelete(DeleteBehavior.Restrict);
    }
}
