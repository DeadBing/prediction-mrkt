using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class EconomicReleaseConfiguration : IEntityTypeConfiguration<EconomicRelease>
{
    public void Configure(EntityTypeBuilder<EconomicRelease> b)
    {
        b.ToTable("economic_releases", t =>
        {
            t.HasCheckConstraint("ck_economic_releases_attempts", "\"Attempts\" >= 0");
            t.HasCheckConstraint("ck_economic_releases_retry", "\"NextAttemptAt\" IS NULL OR \"LastAttemptAt\" IS NOT NULL");
            t.HasCheckConstraint("ck_economic_releases_epsilon", "\"EpsilonUsed\" IS NULL OR \"EpsilonUsed\" >= 0");
            // A market group only exists once both traded values are frozen as numbers.
            t.HasCheckConstraint("ck_economic_releases_market_group",
                "\"PredictionEventId\" IS NULL OR (\"ForecastValueNum\" IS NOT NULL AND \"PreviousValueNum\" IS NOT NULL " +
                "AND \"EpsilonUsed\" IS NOT NULL)");
            // Discovered means "stored but never turned into markets"; every later status requires the group.
            t.HasCheckConstraint("ck_economic_releases_status",
                "(\"Status\" = 'Discovered' AND \"PredictionEventId\" IS NULL) OR (\"Status\" <> 'Discovered' AND \"PredictionEventId\" IS NOT NULL)");
            t.HasCheckConstraint("ck_economic_releases_resolved",
                "(\"Status\" <> 'Resolved') OR (\"Result\" IS NOT NULL AND \"ActualValueNum\" IS NOT NULL " +
                "AND \"EpsilonUsed\" IS NOT NULL AND \"ActualObservedAt\" IS NOT NULL " +
                "AND \"EvidenceJson\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
            t.HasCheckConstraint("ck_economic_releases_actual",
                "(\"ActualValueRaw\" IS NULL) = (\"ActualValueNum\" IS NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Provider).HasMaxLength(40).IsRequired();
        b.Property(x => x.ExternalId).HasMaxLength(EconomicRelease.MaximumExternalIdLength).IsRequired();
        b.Property(x => x.EventName).HasMaxLength(EconomicRelease.MaximumEventNameLength).IsRequired();
        b.Property(x => x.Country).HasConversion<string>().HasMaxLength(8).IsRequired();
        b.Property(x => x.Currency).HasMaxLength(8).IsRequired();
        b.Property(x => x.EventType).HasConversion<string>().HasMaxLength(40).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        b.Property(x => x.Result).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ForecastValueRaw).HasMaxLength(EconomicRelease.MaximumRawValueLength);
        b.Property(x => x.PreviousValueRaw).HasMaxLength(EconomicRelease.MaximumRawValueLength);
        b.Property(x => x.ActualValueRaw).HasMaxLength(EconomicRelease.MaximumRawValueLength);
        b.Property(x => x.ObservedPreviousValueRaw).HasMaxLength(EconomicRelease.MaximumRawValueLength);
        b.Property(x => x.ForecastValueNum).HasPrecision(38, 18);
        b.Property(x => x.PreviousValueNum).HasPrecision(38, 18);
        b.Property(x => x.ActualValueNum).HasPrecision(38, 18);
        b.Property(x => x.ObservedPreviousValueNum).HasPrecision(38, 18);
        b.Property(x => x.EpsilonUsed).HasPrecision(38, 18);
        b.Property(x => x.SkipReason).HasMaxLength(EconomicRelease.MaximumSkipReasonLength);
        b.Property(x => x.LastError).HasMaxLength(EconomicRelease.MaximumErrorLength);
        b.Property(x => x.ProviderDriftNote).HasMaxLength(EconomicRelease.MaximumSkipReasonLength);
        b.Property(x => x.EvidenceJson).HasColumnType("jsonb");
        b.Property(x => x.SourceUrl).HasMaxLength(2_048);
        b.Property(x => x.VerificationSourceUrl).HasMaxLength(2_048);
        b.HasIndex(x => new { x.Provider, x.ExternalId }).IsUnique();
        b.HasIndex(x => new { x.Status, x.PublishTime });
        b.HasIndex(x => new { x.Status, x.NextAttemptAt });
        b.HasIndex(x => x.PublishTime);
        b.HasIndex(x => x.PredictionEventId).IsUnique().HasFilter("\"PredictionEventId\" IS NOT NULL");
        b.HasOne<PredictionEvent>().WithMany().HasForeignKey(x => x.PredictionEventId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EconomicReleaseMarketConfiguration : IEntityTypeConfiguration<EconomicReleaseMarket>
{
    public void Configure(EntityTypeBuilder<EconomicReleaseMarket> b)
    {
        b.ToTable("economic_release_markets", t => t.HasCheckConstraint("ck_economic_release_markets_resolved",
            "(\"ResolutionId\" IS NULL) = (\"ResolvedAt\" IS NULL)"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Variant).HasConversion<string>().HasMaxLength(20).IsRequired();
        b.HasIndex(x => x.MarketId).IsUnique();
        b.HasIndex(x => new { x.ReleaseId, x.Variant }).IsUnique();
        b.HasIndex(x => x.ResolutionId).IsUnique().HasFilter("\"ResolutionId\" IS NOT NULL");
        b.HasOne<EconomicRelease>().WithMany().HasForeignKey(x => x.ReleaseId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Market>().WithOne().HasForeignKey<EconomicReleaseMarket>(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MarketResolution>().WithMany().HasForeignKey(x => x.ResolutionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EconomicCalendarSyncStateConfiguration : IEntityTypeConfiguration<EconomicCalendarSyncState>
{
    public void Configure(EntityTypeBuilder<EconomicCalendarSyncState> b)
    {
        b.ToTable("economic_calendar_sync_states", t => t.HasCheckConstraint("ck_economic_calendar_sync_attempts", "\"Attempts\" >= 0"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Provider).HasMaxLength(40).IsRequired();
        b.Property(x => x.LastError).HasMaxLength(EconomicRelease.MaximumErrorLength);
        b.HasIndex(x => x.Provider).IsUnique();
    }
}

internal sealed class ReferenceSubscriptionHealthConfiguration : IEntityTypeConfiguration<ReferenceSubscriptionHealth>
{
    public void Configure(EntityTypeBuilder<ReferenceSubscriptionHealth> b)
    {
        b.ToTable("reference_subscription_health", t => t.HasCheckConstraint(
            "ck_reference_subscription_health_connected",
            "NOT \"Connected\" OR \"LastAcknowledgedAt\" IS NOT NULL"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Provider).HasMaxLength(40).IsRequired();
        b.Property(x => x.ActiveSymbols).HasMaxLength(ReferenceSubscriptionHealth.MaximumSymbolsLength);
        b.Property(x => x.FallbackSymbols).HasMaxLength(ReferenceSubscriptionHealth.MaximumSymbolsLength);
        b.Property(x => x.LastFailureReason).HasMaxLength(ReferenceSubscriptionHealth.MaximumReasonLength);
        b.HasIndex(x => x.Provider).IsUnique();
    }
}
