using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Wallet;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class MarketDisputeConfiguration : IEntityTypeConfiguration<MarketDispute>
{
    public void Configure(EntityTypeBuilder<MarketDispute> b)
    {
        b.ToTable("market_disputes", table =>
        {
            table.HasCheckConstraint("ck_market_disputes_bond", $"\"BondAtoms\" BETWEEN {MarketDisputeBond.MinimumAtoms} AND {MarketDisputeBond.MaximumAtoms}");
            table.HasCheckConstraint("ck_market_disputes_eligibility", "\"EligibleQuantityAtClose\" > 0 AND \"ExposureAtomsAtClose\" > 0");
            table.HasCheckConstraint("ck_market_disputes_deadline", "\"SubmittedAt\" < \"ChallengeEndsAt\"");
            table.HasCheckConstraint("ck_market_disputes_status", "(" +
                "\"Status\" = 'PendingReview' AND \"BondStatus\" IN ('Reserved', 'AwaitingDeposit') AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (" +
                "\"Status\" = 'Accepted' AND \"BondStatus\" = 'Released' AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (" +
                "\"Status\" = 'Rejected' AND \"BondStatus\" = 'Forfeited' AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (" +
                "\"Status\" = 'Resolved' AND \"BondStatus\" = 'Released' AND \"ResolvedByResolutionId\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Reason).HasMaxLength(MarketDispute.MaximumReasonLength).IsRequired();
        b.Property(x => x.EligibilitySnapshotJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.BondStatus).HasConversion<string>().HasMaxLength(20);
        b.HasIndex(x => new { x.EventId, x.SubmittedByUserId }).IsUnique();
        b.HasIndex(x => new { x.SubmittedByUserId, x.ClientRequestId }).IsUnique();
        b.HasIndex(x => new { x.MarketId, x.ResolutionId, x.Status });
        b.HasIndex(x => new { x.Status, x.SubmittedAt });
        b.HasOne<PredictionEvent>().WithMany().HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Market>().WithMany().HasForeignKey(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        // ResolutionId is a polymorphic revision identifier: baseline MarketResolution or a confirmed
        // ResolutionCorrection. PostgreSQL cannot enforce that union with a conventional foreign key.
        b.HasOne<User>().WithMany().HasForeignKey(x => x.SubmittedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<WalletAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ResolutionCorrection>().WithMany().HasForeignKey(x => x.ResolvedByResolutionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Decision).WithOne().HasForeignKey<DisputeDecision>(x => x.DisputeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DisputeDecisionConfiguration : IEntityTypeConfiguration<DisputeDecision>
{
    public void Configure(EntityTypeBuilder<DisputeDecision> b)
    {
        b.ToTable("dispute_decisions", table =>
            table.HasCheckConstraint("ck_dispute_decisions_kind", "\"Kind\" IN ('Accept', 'Reject')"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Reason).HasMaxLength(DisputeDecision.MaximumReasonLength).IsRequired();
        b.HasIndex(x => x.DisputeId).IsUnique();
        b.HasOne<PredictionMarket.Domain.Administration.AdminAccount>().WithMany().HasForeignKey(x => x.AdminUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ResolutionIncidentConfiguration : IEntityTypeConfiguration<ResolutionIncident>
{
    public void Configure(EntityTypeBuilder<ResolutionIncident> b)
    {
        b.ToTable("resolution_incidents", table =>
        {
            table.HasCheckConstraint("ck_resolution_incidents_status", "(" +
                "\"Status\" = 'Open' AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (" +
                "\"Status\" = 'Resolved' AND \"ResolvedByResolutionId\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
            table.HasCheckConstraint("ck_resolution_incidents_trigger", "(" +
                "\"Trigger\" = 'AcceptedDispute' AND \"TriggerDisputeId\" IS NOT NULL AND \"ObservedReferenceCandleId\" IS NULL AND \"OpenedByUserId\" IS NOT NULL) OR (" +
                "\"Trigger\" = 'ProviderCorrection' AND \"TriggerDisputeId\" IS NULL AND \"ObservedReferenceCandleId\" IS NOT NULL AND \"OpenedByUserId\" IS NULL) OR (" +
                "\"Trigger\" = 'Manual' AND \"TriggerDisputeId\" IS NULL AND \"ObservedReferenceCandleId\" IS NULL AND \"OpenedByUserId\" IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Trigger).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Summary).HasMaxLength(ResolutionIncident.MaximumSummaryLength).IsRequired();
        b.HasIndex(x => x.TriggerDisputeId).IsUnique().HasFilter("\"TriggerDisputeId\" IS NOT NULL");
        b.HasIndex(x => x.ObservedReferenceCandleId).IsUnique().HasFilter("\"ObservedReferenceCandleId\" IS NOT NULL");
        b.HasIndex(x => new { x.Status, x.OpenedAt });
        b.HasIndex(x => new { x.MarketId, x.BaselineResolutionId, x.Status });
        b.HasOne<Market>().WithMany().HasForeignKey(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MarketResolution>().WithMany().HasForeignKey(x => x.BaselineResolutionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MarketDispute>().WithMany().HasForeignKey(x => x.TriggerDisputeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ReferenceCandle>().WithMany().HasForeignKey(x => x.ObservedReferenceCandleId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PredictionMarket.Domain.Administration.AdminAccount>().WithMany().HasForeignKey(x => x.OpenedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ResolutionCorrection>().WithMany().HasForeignKey(x => x.ResolvedByResolutionId).OnDelete(DeleteBehavior.Restrict);
    }
}
