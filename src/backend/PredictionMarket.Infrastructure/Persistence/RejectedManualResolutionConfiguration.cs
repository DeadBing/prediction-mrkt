using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class RejectedManualResolutionConfiguration : IEntityTypeConfiguration<RejectedManualResolution>
{
    public void Configure(EntityTypeBuilder<RejectedManualResolution> b)
    {
        b.ToTable("rejected_manual_resolutions", t => t.HasCheckConstraint("ck_rejected_manual_resolution",
            """ "Revision" > 0 AND "Method" IN ('Manual','Void') AND jsonb_typeof("PayoutsJson") = 'array' AND jsonb_array_length("PayoutsJson") >= 2 """));
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.HasOne<Market>().WithMany().HasForeignKey(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.MarketId, x.Revision }).IsUnique();
        b.Property(x => x.Method).HasConversion<string>().HasMaxLength(40);
        b.Property(x => x.EvidenceJson).HasColumnType("jsonb");
        b.Property(x => x.PayoutsJson).HasColumnType("jsonb");
        b.Property(x => x.Reason).HasMaxLength(500);
    }
}
