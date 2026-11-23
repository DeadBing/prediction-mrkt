using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class FootballMatchConfiguration : IEntityTypeConfiguration<FootballMatch>
{
    public void Configure(EntityTypeBuilder<FootballMatch> b)
    {
        b.ToTable("football_matches", t =>
        {
            t.HasCheckConstraint("ck_football_matches_attempts", "\"Attempts\" >= 0");
            t.HasCheckConstraint("ck_football_matches_retry", "\"NextAttemptAt\" IS NULL OR \"LastAttemptAt\" IS NOT NULL");
            t.HasCheckConstraint("ck_football_matches_sport", "\"Sport\" = 'soccer'");
            t.HasCheckConstraint("ck_football_matches_status",
                "(\"Status\" = 'Discovered' AND \"PredictionEventId\" IS NULL) OR (\"Status\" <> 'Discovered' AND \"PredictionEventId\" IS NOT NULL)");
            t.HasCheckConstraint("ck_football_matches_scores",
                "(\"HomeScore\" IS NULL) = (\"AwayScore\" IS NULL)");
            t.HasCheckConstraint("ck_football_matches_score_range",
                "(\"HomeScore\" IS NULL OR \"HomeScore\" >= 0) AND (\"AwayScore\" IS NULL OR \"AwayScore\" >= 0)");
            t.HasCheckConstraint("ck_football_matches_resolved",
                "(\"Status\" <> 'Resolved') OR (\"Result\" IS NOT NULL AND \"HomeScore\" IS NOT NULL AND \"AwayScore\" IS NOT NULL " +
                "AND \"ScoreObservedAt\" IS NOT NULL AND \"EvidenceJson\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Provider).HasMaxLength(40).IsRequired();
        b.Property(x => x.ExternalEventId).HasMaxLength(FootballMatch.MaximumExternalIdLength).IsRequired();
        b.Property(x => x.Sport).HasMaxLength(16).IsRequired();
        b.Property(x => x.SportKey).HasMaxLength(FootballMatch.MaximumSportKeyLength).IsRequired();
        b.Property(x => x.LeagueTitle).HasMaxLength(FootballMatch.MaximumLeagueTitleLength).IsRequired();
        b.Property(x => x.HomeTeam).HasMaxLength(FootballMatch.MaximumTeamNameLength).IsRequired();
        b.Property(x => x.AwayTeam).HasMaxLength(FootballMatch.MaximumTeamNameLength).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        b.Property(x => x.Result).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ProbabilitySource).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.SkipReason).HasMaxLength(FootballMatch.MaximumSkipReasonLength);
        b.Property(x => x.LastError).HasMaxLength(FootballMatch.MaximumErrorLength);
        b.Property(x => x.ProviderDriftNote).HasMaxLength(FootballMatch.MaximumSkipReasonLength);
        b.Property(x => x.EvidenceJson).HasColumnType("jsonb");
        b.Property(x => x.SourceUrl).HasMaxLength(2_048);
        b.Property(x => x.VerificationSourceUrl).HasMaxLength(2_048);
        b.HasIndex(x => new { x.Provider, x.ExternalEventId }).IsUnique();
        b.HasIndex(x => new { x.Status, x.CommenceTime });
        b.HasIndex(x => new { x.Status, x.NextAttemptAt });
        b.HasIndex(x => x.CommenceTime);
        b.HasIndex(x => x.PredictionEventId).IsUnique().HasFilter("\"PredictionEventId\" IS NOT NULL");
        b.HasOne<PredictionEvent>().WithMany().HasForeignKey(x => x.PredictionEventId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FootballMatchMarketConfiguration : IEntityTypeConfiguration<FootballMatchMarket>
{
    public void Configure(EntityTypeBuilder<FootballMatchMarket> b)
    {
        b.ToTable("football_match_markets", t => t.HasCheckConstraint("ck_football_match_markets_resolved",
            "(\"ResolutionId\" IS NULL) = (\"ResolvedAt\" IS NULL)"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Variant).HasConversion<string>().HasMaxLength(20).IsRequired();
        b.HasIndex(x => x.MarketId).IsUnique();
        b.HasIndex(x => new { x.MatchId, x.Variant }).IsUnique();
        b.HasIndex(x => x.ResolutionId).IsUnique().HasFilter("\"ResolutionId\" IS NOT NULL");
        b.HasOne<FootballMatch>().WithMany().HasForeignKey(x => x.MatchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Market>().WithOne().HasForeignKey<FootballMatchMarket>(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MarketResolution>().WithMany().HasForeignKey(x => x.ResolutionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FootballLeagueConfiguration : IEntityTypeConfiguration<FootballLeague>
{
    public void Configure(EntityTypeBuilder<FootballLeague> b)
    {
        b.ToTable("football_leagues");
        b.HasKey(x => x.Id);
        b.Property(x => x.SportKey).HasMaxLength(FootballMatch.MaximumSportKeyLength).IsRequired();
        b.Property(x => x.TitleEn).HasMaxLength(FootballMatch.MaximumLeagueTitleLength).IsRequired();
        b.Property(x => x.TitleRu).HasMaxLength(FootballMatch.MaximumLeagueTitleLength).IsRequired();
        b.HasIndex(x => x.SportKey).IsUnique();
        b.HasIndex(x => x.SortOrder);
    }
}

internal sealed class FootballOddsQuoteConfiguration : IEntityTypeConfiguration<FootballOddsQuote>
{
    public void Configure(EntityTypeBuilder<FootballOddsQuote> b)
    {
        b.ToTable("football_odds_quotes", t => t.HasCheckConstraint("ck_football_odds_quotes_price", "\"Price\" > 0"));
        b.HasKey(x => x.Id);
        b.Property(x => x.ExternalEventId).HasMaxLength(FootballMatch.MaximumExternalIdLength).IsRequired();
        b.Property(x => x.Bookmaker).HasMaxLength(FootballOddsQuote.MaximumBookmakerLength).IsRequired();
        b.Property(x => x.Market).HasMaxLength(20).IsRequired();
        b.Property(x => x.Outcome).HasMaxLength(FootballOddsQuote.MaximumOutcomeLength).IsRequired();
        b.Property(x => x.Price).HasPrecision(18, 6);
        b.HasIndex(x => new { x.MatchId, x.FetchedAt });
        b.HasIndex(x => x.ExternalEventId);
        b.HasOne<FootballMatch>().WithMany().HasForeignKey(x => x.MatchId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FootballOddsApiRequestLogConfiguration : IEntityTypeConfiguration<FootballOddsApiRequestLog>
{
    public void Configure(EntityTypeBuilder<FootballOddsApiRequestLog> b)
    {
        b.ToTable("football_odds_api_request_logs", t =>
            t.HasCheckConstraint("ck_football_odds_api_request_logs_credits", "\"CreditsUsed\" >= 0"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Endpoint).HasMaxLength(FootballOddsApiRequestLog.MaximumEndpointLength).IsRequired();
        b.Property(x => x.RequestType).HasMaxLength(40).IsRequired();
        b.Property(x => x.SportKey).HasMaxLength(FootballMatch.MaximumSportKeyLength);
        b.Property(x => x.Error).HasMaxLength(FootballOddsApiRequestLog.MaximumErrorLength);
        b.HasIndex(x => x.Timestamp);
        b.HasIndex(x => new { x.RequestType, x.Timestamp });
    }
}

internal sealed class FootballOddsSyncStateConfiguration : IEntityTypeConfiguration<FootballOddsSyncState>
{
    public void Configure(EntityTypeBuilder<FootballOddsSyncState> b)
    {
        b.ToTable("football_odds_sync_states", t => t.HasCheckConstraint("ck_football_odds_sync_attempts", "\"Attempts\" >= 0"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Provider).HasMaxLength(40).IsRequired();
        b.Property(x => x.LastError).HasMaxLength(FootballMatch.MaximumErrorLength);
        b.HasIndex(x => x.Provider).IsUnique();
    }
}

internal sealed class FootballOddsMonthlyCreditUsageConfiguration : IEntityTypeConfiguration<FootballOddsMonthlyCreditUsage>
{
    public void Configure(EntityTypeBuilder<FootballOddsMonthlyCreditUsage> b)
    {
        b.ToTable("football_odds_monthly_credit_usage", t =>
        {
            t.HasCheckConstraint("ck_football_odds_monthly_credit_usage_used", "\"CreditsUsed\" >= 0");
            t.HasCheckConstraint("ck_football_odds_monthly_credit_usage_month", "\"UtcMonth\" BETWEEN 1 AND 12");
        });
        b.HasKey(x => new { x.UtcYear, x.UtcMonth });
    }
}

internal sealed class FootballProtocolConfiguration : IEntityTypeConfiguration<FootballProtocol>
{
    public void Configure(EntityTypeBuilder<FootballProtocol> b)
    {
        b.ToTable("football_protocols", table =>
        {
            table.HasCheckConstraint("ck_football_protocol_confirm", """
                ("ConfirmedBy" IS NULL AND "ConfirmedAt" IS NULL) OR
                ("ConfirmedBy" IS NOT NULL AND "ConfirmedAt" IS NOT NULL AND "ConfirmedBy" <> "ProposedBy" AND "SupersededAt" IS NULL)
                """);
        });
        b.HasKey(x => x.Id);
        b.HasOne<FootballMatch>().WithMany().HasForeignKey(x => x.MatchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PredictionMarket.Domain.Resolution.ResolutionIncident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PredictionMarket.Domain.Administration.AdminAccount>().WithMany().HasForeignKey(x => x.ProposedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PredictionMarket.Domain.Administration.AdminAccount>().WithMany().HasForeignKey(x => x.ConfirmedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.MatchId).IsUnique().HasFilter("\"SupersededAt\" IS NULL");
        b.Property(x => x.SourceUrl).HasMaxLength(500);
    }
}
