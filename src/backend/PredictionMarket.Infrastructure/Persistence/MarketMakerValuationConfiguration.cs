using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Trading;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class MarketMakerValuationConfiguration : IEntityTypeConfiguration<MarketMakerValuation>
{
    public void Configure(EntityTypeBuilder<MarketMakerValuation> b)
    {
        b.ToTable("market_maker_valuations", t => t.HasCheckConstraint("ck_mm_valuation_time",
            "\"ObservedAt\" <= \"CreatedAt\" AND \"ValidUntil\" > \"CreatedAt\" AND \"ValidUntil\" <= \"ObservedAt\" + interval '15 minutes'"));
        b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Model).HasMaxLength(80).IsRequired();
        b.Property(x => x.BindingHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.InputHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.EvidenceJson).HasMaxLength(262144).IsRequired();
        b.Property(x => x.FairValueJson).HasMaxLength(4000).IsRequired();
        b.HasIndex(x => new { x.MarketId, x.ApprovedProposalId, x.ObservedAt, x.CreatedAt });
        b.HasOne<Market>().WithMany().HasForeignKey(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MarketMakerCapitalProposal>().WithMany().HasForeignKey(x => x.ApprovedProposalId).OnDelete(DeleteBehavior.Restrict);
    }
}
