using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class MarketMakerCapitalConfiguration : IEntityTypeConfiguration<MarketMakerCapital>
{
    public void Configure(EntityTypeBuilder<MarketMakerCapital> b)
    {
        b.ToTable("market_maker_capital", t =>
        {
            t.HasCheckConstraint("ck_mm_capital_amounts", "\"FundedAtoms\" > 0 AND \"MaxLossAtoms\" BETWEEN 0 AND \"FundedAtoms\" AND \"ReservedRiskAtoms\" >= 0 AND \"ReturnedAtoms\" >= 0 AND \"FinalLossAtoms\" >= 0 AND \"Revision\" > 0");
            t.HasCheckConstraint("ck_mm_capital_reservation", "(\"ReturnedAt\" IS NULL AND \"ReservedRiskAtoms\" >= \"MaxLossAtoms\") OR (\"ReturnedAt\" IS NOT NULL AND \"ReservedRiskAtoms\" = 0)");
        });
        b.HasKey(x => x.MarketId); b.Property(x => x.MarketId).ValueGeneratedNever();
        b.Property(x => x.PnlBasisVersion).HasDefaultValue(0);
        b.HasIndex(x => x.AccountId).IsUnique();
        b.HasOne<Market>().WithOne().HasForeignKey<MarketMakerCapital>(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<WalletAccount>().WithOne().HasForeignKey<MarketMakerCapital>(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MarketMakerCapitalProposal>().WithMany().HasForeignKey(x => x.ApprovedProposalId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MarketMakerCapitalProposalConfiguration : IEntityTypeConfiguration<MarketMakerCapitalProposal>
{
    public void Configure(EntityTypeBuilder<MarketMakerCapitalProposal> b)
    {
        b.ToTable("market_maker_capital_proposals", t =>
        {
            t.HasCheckConstraint("ck_mm_capital_approval", "\"ExpectedRevision\" >= 0 AND ((\"ConfirmedAt\" IS NULL AND \"ConfirmedBy\" IS NULL) OR (\"ConfirmedAt\" IS NOT NULL AND \"ConfirmedBy\" IS NOT NULL AND \"CancelledAt\" IS NULL))");
        });
        b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        // Text preserves the canonical request bytes used for idempotency comparisons.
        b.Property(x => x.RequestJson).HasMaxLength(4000).IsRequired();
        b.HasIndex(x => x.MarketId).IsUnique().HasFilter("\"ConfirmedAt\" IS NULL AND \"CancelledAt\" IS NULL");
        b.HasOne<Market>().WithMany().HasForeignKey(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PredictionMarket.Domain.Administration.AdminAccount>().WithMany().HasForeignKey(x => x.ProposedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PredictionMarket.Domain.Administration.AdminAccount>().WithMany().HasForeignKey(x => x.ConfirmedBy).OnDelete(DeleteBehavior.Restrict);
    }
}
