using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Administration;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class FootballProtocolRevisionConfiguration : IEntityTypeConfiguration<FootballProtocolRevision>
{
    public void Configure(EntityTypeBuilder<FootballProtocolRevision> b)
    {
        b.ToTable("football_protocol_revisions", table =>
        {
            table.HasCheckConstraint("ck_football_protocol_revision_confirmed", """
                ("ConfirmedBy" IS NULL AND "ConfirmedAt" IS NULL) OR
                ("ConfirmedBy" IS NOT NULL AND "ConfirmedAt" IS NOT NULL AND "ConfirmedBy" <> "ProposedBy" AND "SupersededAt" IS NULL)
                """);
            table.HasCheckConstraint("ck_football_protocol_revision_chain", """
                ("RevisionNumber" = 1 AND "PreviousRevisionId" IS NULL) OR
                ("RevisionNumber" > 1 AND "PreviousRevisionId" IS NOT NULL AND "PreviousRevisionId" <> "Id")
                """);
        });
        b.HasKey(x => x.Id);
        b.HasOne<FootballMatch>().WithMany().HasForeignKey(x => x.MatchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<FootballProtocol>().WithMany().HasForeignKey(x => x.OriginalProtocolId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<FootballProtocolRevision>().WithMany().HasForeignKey(x => x.PreviousRevisionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ResolutionIncident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AdminAccount>().WithMany().HasForeignKey(x => x.ProposedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AdminAccount>().WithMany().HasForeignKey(x => x.ConfirmedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.MatchId).IsUnique().HasFilter("\"ConfirmedAt\" IS NULL AND \"SupersededAt\" IS NULL");
        b.HasIndex(x => new { x.MatchId, x.RevisionNumber }).IsUnique().HasFilter("\"SupersededAt\" IS NULL");
        b.Property(x => x.SourceUrl).HasMaxLength(500);
    }
}
