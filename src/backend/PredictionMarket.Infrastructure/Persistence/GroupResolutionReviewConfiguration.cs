using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class GroupResolutionReviewConfiguration : IEntityTypeConfiguration<GroupResolutionReview>
{
    public void Configure(EntityTypeBuilder<GroupResolutionReview> b)
    {
        b.ToTable("group_resolution_reviews", t => t.HasCheckConstraint("ck_group_review_signatures",
            """("ConfirmedAt" IS NULL AND "ConfirmedBy" IS NULL) OR ("ConfirmedAt" IS NOT NULL AND "ConfirmedBy" IS NOT NULL AND "ConfirmedBy" <> "ProposedBy" AND "SupersededAt" IS NULL)"""));
        b.HasKey(x => x.Id);
        b.Property(x => x.Reason).HasMaxLength(500);
        b.Property(x => x.SourceUrl).HasMaxLength(1000);
        b.Property(x => x.FactsJson).HasColumnType("text").IsRequired();
        b.HasOne<PredictionEvent>().WithMany().HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ResolutionIncident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AdminAccount>().WithMany().HasForeignKey(x => x.ProposedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AdminAccount>().WithMany().HasForeignKey(x => x.ConfirmedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.EventId).IsUnique().HasFilter(""" "ConfirmedAt" IS NULL AND "SupersededAt" IS NULL """);
    }
}
