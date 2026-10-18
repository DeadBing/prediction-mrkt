using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Wallet;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class ResolutionCorrectionConfiguration : IEntityTypeConfiguration<ResolutionCorrection>
{
    public void Configure(EntityTypeBuilder<ResolutionCorrection> b)
    {
        b.ToTable("resolution_corrections", table =>
        {
            table.HasCheckConstraint("ck_resolution_corrections_revision", "\"RevisionNumber\" >= 2");
            table.HasCheckConstraint("ck_resolution_corrections_chain", "(\"RevisionNumber\" = 2 AND \"SupersedesCorrectionId\" IS NULL) OR (\"RevisionNumber\" > 2 AND \"SupersedesCorrectionId\" IS NOT NULL)");
            table.HasCheckConstraint("ck_resolution_corrections_review", "(\"Status\" = 'Proposed' AND \"ConfirmedByUserId\" IS NULL AND \"ConfirmedAt\" IS NULL AND \"RejectedByUserId\" IS NULL AND \"RejectedAt\" IS NULL) OR (\"Status\" = 'Confirmed' AND \"ConfirmedByUserId\" IS NOT NULL AND \"ConfirmedAt\" IS NOT NULL AND \"RejectedByUserId\" IS NULL AND \"RejectedAt\" IS NULL) OR (\"Status\" = 'Rejected' AND \"RejectedByUserId\" IS NOT NULL AND \"RejectedAt\" IS NOT NULL AND \"ConfirmedByUserId\" IS NULL AND \"ConfirmedAt\" IS NULL)");
            table.HasCheckConstraint("ck_resolution_corrections_compensation", "\"CompensationAtoms\" >= 0 AND ((\"CompensatedAt\" IS NULL AND \"CompensationJournalId\" IS NULL AND \"CompensationAtoms\" = 0) OR (\"CompensatedAt\" IS NOT NULL AND ((\"CompensationAtoms\" = 0 AND \"CompensationJournalId\" IS NULL) OR (\"CompensationAtoms\" > 0 AND \"CompensationJournalId\" IS NOT NULL))))");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Method).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Reason).HasMaxLength(2_000).IsRequired();
        b.Property(x => x.EvidenceJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.SourceUrl).HasMaxLength(2_048);
        b.HasIndex(x => new { x.MarketId, x.RevisionNumber }).IsUnique();
        b.HasIndex(x => x.MarketId).HasFilter("\"Status\" = 'Proposed'").IsUnique();
        b.HasIndex(x => new { x.IncidentId, x.RevisionNumber });
        b.HasOne<Market>().WithMany().HasForeignKey(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MarketResolution>().WithMany().HasForeignKey(x => x.BaselineResolutionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ResolutionCorrection>().WithMany().HasForeignKey(x => x.SupersedesCorrectionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ResolutionIncident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Outcome>().WithMany().HasForeignKey(x => x.WinningOutcomeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PredictionMarket.Domain.Administration.AdminAccount>().WithMany().HasForeignKey(x => x.ProposedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PredictionMarket.Domain.Administration.AdminAccount>().WithMany().HasForeignKey(x => x.ConfirmedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PredictionMarket.Domain.Administration.AdminAccount>().WithMany().HasForeignKey(x => x.RejectedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LedgerJournal>().WithMany().HasForeignKey(x => x.CompensationJournalId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Payouts).WithOne().HasForeignKey(x => x.CorrectionId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Payouts).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class ResolutionCorrectionPayoutConfiguration : IEntityTypeConfiguration<ResolutionCorrectionPayout>
{
    public void Configure(EntityTypeBuilder<ResolutionCorrectionPayout> b)
    {
        b.ToTable("resolution_correction_payouts", table =>
            table.HasCheckConstraint("ck_resolution_correction_payout", "\"PayoutAtoms\" BETWEEN 0 AND 10000"));
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.CorrectionId, x.OutcomeId }).IsUnique();
        b.HasOne<Outcome>().WithMany().HasForeignKey(x => x.OutcomeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ResolutionCompensationPaymentConfiguration : IEntityTypeConfiguration<ResolutionCompensationPayment>
{
    public void Configure(EntityTypeBuilder<ResolutionCompensationPayment> b)
    {
        b.ToTable("resolution_compensation_payments", table =>
            table.HasCheckConstraint("ck_resolution_compensation_payment", "\"TargetEntitlementAtoms\" >= 0 AND \"AlreadyCreditedAtoms\" >= 0 AND \"PaidAtoms\" > 0 AND \"PaidAtoms\" = GREATEST(\"TargetEntitlementAtoms\" - \"AlreadyCreditedAtoms\", 0)"));
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.CorrectionId, x.AccountId }).IsUnique();
        b.HasOne<ResolutionCorrection>().WithMany().HasForeignKey(x => x.CorrectionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<WalletAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
