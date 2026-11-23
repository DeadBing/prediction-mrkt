using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Resolution;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class NaturalEarthquakeCountryConfiguration : IEntityTypeConfiguration<NaturalEarthquakeCountry>
{
    public void Configure(EntityTypeBuilder<NaturalEarthquakeCountry> b)
    {
        b.ToTable("natural_earthquake_countries", t => t.HasCheckConstraint(
            "ck_natural_earthquake_countries_code", "char_length(\"Code\") = 2"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Code).HasMaxLength(NaturalMarketLimits.MaximumCountryCodeLength).IsRequired();
        b.Property(x => x.NameEn).HasMaxLength(NaturalMarketLimits.MaximumNameLength).IsRequired();
        b.Property(x => x.NameRu).HasMaxLength(NaturalMarketLimits.MaximumNameLength).IsRequired();
        b.Property(x => x.LocativePhraseRu).HasMaxLength(NaturalMarketLimits.MaximumNameLength).IsRequired();
        b.HasIndex(x => x.Code).IsUnique();
        b.HasIndex(x => new { x.IsActive, x.SortOrder });
    }
}

internal sealed class NaturalWeatherCityConfiguration : IEntityTypeConfiguration<NaturalWeatherCity>
{
    public void Configure(EntityTypeBuilder<NaturalWeatherCity> b)
    {
        b.ToTable("natural_weather_cities", t =>
        {
            t.HasCheckConstraint("ck_natural_weather_cities_latitude", "\"Latitude\" BETWEEN -90 AND 90");
            t.HasCheckConstraint("ck_natural_weather_cities_longitude", "\"Longitude\" BETWEEN -180 AND 180");
            t.HasCheckConstraint("ck_natural_weather_cities_elevation", "\"Elevation\" BETWEEN -500 AND 9000");
            t.HasCheckConstraint("ck_natural_weather_cities_location_id",
                "\"OpenMeteoLocationId\" IS NULL OR \"OpenMeteoLocationId\" > 0");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Code).HasMaxLength(NaturalMarketLimits.MaximumCityCodeLength).IsRequired();
        b.Property(x => x.CityNameEn).HasMaxLength(NaturalMarketLimits.MaximumNameLength).IsRequired();
        b.Property(x => x.CityNameRu).HasMaxLength(NaturalMarketLimits.MaximumNameLength).IsRequired();
        b.Property(x => x.LocativePhraseRu).HasMaxLength(NaturalMarketLimits.MaximumNameLength).IsRequired();
        b.Property(x => x.CountryNameEn).HasMaxLength(NaturalMarketLimits.MaximumNameLength).IsRequired();
        b.Property(x => x.CountryNameRu).HasMaxLength(NaturalMarketLimits.MaximumNameLength).IsRequired();
        b.Property(x => x.CountryCode).HasMaxLength(NaturalMarketLimits.MaximumCountryCodeLength).IsRequired();
        b.Property(x => x.TimeZoneId).HasMaxLength(NaturalMarketLimits.MaximumTimeZoneLength).IsRequired();
        b.Property(x => x.Latitude).HasPrecision(9, 6);
        b.Property(x => x.Longitude).HasPrecision(9, 6);
        b.Property(x => x.Elevation).HasPrecision(8, 2);
        b.HasIndex(x => x.Code).IsUnique();
        b.HasIndex(x => new { x.IsActive, x.SortOrder });
    }
}

internal sealed class NaturalEarthquakeObservationConfiguration : IEntityTypeConfiguration<NaturalEarthquakeObservation>
{
    public void Configure(EntityTypeBuilder<NaturalEarthquakeObservation> b)
    {
        b.ToTable("natural_earthquake_observations", t =>
        {
            t.HasCheckConstraint("ck_natural_earthquake_observations_latitude", "\"Latitude\" BETWEEN -90 AND 90");
            t.HasCheckConstraint("ck_natural_earthquake_observations_longitude", "\"Longitude\" BETWEEN -180 AND 180");
            t.HasCheckConstraint("ck_natural_earthquake_observations_magnitude", "\"Magnitude\" BETWEEN -2 AND 12");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Provider).HasMaxLength(NaturalMarketLimits.MaximumProviderLength).IsRequired();
        b.Property(x => x.ExternalId).HasMaxLength(NaturalMarketLimits.MaximumExternalIdLength).IsRequired();
        b.Property(x => x.CountryCode).HasMaxLength(NaturalMarketLimits.MaximumCountryCodeLength).IsRequired();
        b.Property(x => x.Place).HasMaxLength(NaturalMarketLimits.MaximumPlaceLength);
        b.Property(x => x.GeoVersion).HasMaxLength(NaturalMarketLimits.MaximumGeoVersionLength).IsRequired();
        b.Property(x => x.Magnitude).HasColumnType("numeric");
        b.Property(x => x.Latitude).HasPrecision(9, 6);
        b.Property(x => x.Longitude).HasPrecision(9, 6);
        b.Property(x => x.DepthKm).HasPrecision(9, 3);
        // The provider event id is the deduplication key: one quake can never be counted twice.
        b.HasIndex(x => new { x.Provider, x.ExternalId }).IsUnique();
        // Counting and the monthly maximum both scan one country-month of a single provider.
        b.HasIndex(x => new { x.Provider, x.CountryCode, x.OccurredAt });
        b.HasIndex(x => x.OccurredAt);
    }
}

internal sealed class NaturalEarthquakeIngestionConfiguration : IEntityTypeConfiguration<NaturalEarthquakeIngestion>
{
    public void Configure(EntityTypeBuilder<NaturalEarthquakeIngestion> b)
    {
        b.ToTable("natural_earthquake_ingestions", t =>
        {
            t.HasCheckConstraint("ck_natural_earthquake_ingestions_window", "\"WindowStart\" < \"WindowEnd\"");
            t.HasCheckConstraint("ck_natural_earthquake_ingestions_attempts", "\"Attempts\" >= 0");
            t.HasCheckConstraint("ck_natural_earthquake_ingestions_events", "\"EventsStored\" >= 0");
            t.HasCheckConstraint("ck_natural_earthquake_ingestions_retry",
                "\"NextAttemptAt\" IS NULL OR \"LastAttemptAt\" IS NOT NULL");
            // A window can only be final once it has been read after it ended.
            t.HasCheckConstraint("ck_natural_earthquake_ingestions_completed",
                "\"CompletedAt\" IS NULL OR (\"LastSuccessAt\" IS NOT NULL AND \"CompletedAt\" >= \"WindowEnd\")");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Provider).HasMaxLength(NaturalMarketLimits.MaximumProviderLength).IsRequired();
        b.Property(x => x.GeoVersion).HasMaxLength(NaturalMarketLimits.MaximumGeoVersionLength).IsRequired();
        b.Property(x => x.LastError).HasMaxLength(NaturalMarketLimits.MaximumErrorLength);
        b.Property(x => x.MinimumMagnitude).HasColumnType("numeric");
        // A different boundary dataset or magnitude filter is a different ingestion, never a reuse of this one.
        b.HasIndex(x => new { x.Provider, x.WindowStart, x.GeoVersion, x.MinimumMagnitude }).IsUnique();
        b.HasIndex(x => new { x.Provider, x.CompletedAt });
    }
}

internal sealed class NaturalEarthquakeOccurrenceConfiguration : IEntityTypeConfiguration<NaturalEarthquakeOccurrence>
{
    public void Configure(EntityTypeBuilder<NaturalEarthquakeOccurrence> b)
    {
        b.ToTable("natural_earthquake_occurrences", t =>
        {
            t.HasCheckConstraint("ck_natural_earthquake_occurrences_period", "\"PeriodStart\" < \"PeriodEnd\"");
            t.HasCheckConstraint("ck_natural_earthquake_occurrences_history",
                "\"HistoryStart\" < \"HistoryEnd\" AND \"HistoryEnd\" <= \"PeriodStart\" AND \"HistoryMonths\" >= 1");
            t.HasCheckConstraint("ck_natural_earthquake_occurrences_thresholds",
                "\"CalculatedMagnitude\" BETWEEN 1 AND 12 AND \"CalculatedCount\" >= 1");
            t.HasCheckConstraint("ck_natural_earthquake_occurrences_probability",
                "\"MagnitudeRawProbabilityBps\" BETWEEN 0 AND 10000 AND \"CountRawProbabilityBps\" BETWEEN 0 AND 10000 " +
                "AND \"MagnitudeBaseProbabilityBps\" BETWEEN 1 AND 9999 AND \"CountBaseProbabilityBps\" BETWEEN 1 AND 9999");
            t.HasCheckConstraint("ck_natural_earthquake_occurrences_attempts", "\"Attempts\" >= 0");
            t.HasCheckConstraint("ck_natural_earthquake_occurrences_retry",
                "\"NextAttemptAt\" IS NULL OR \"LastAttemptAt\" IS NOT NULL");
            // Markets are written in the same transaction as the occurrence, so every stored row already owns them.
            t.HasCheckConstraint("ck_natural_earthquake_occurrences_markets",
                "\"PredictionEventId\" IS NOT NULL AND \"MarketsCreatedAt\" IS NOT NULL");
            t.HasCheckConstraint("ck_natural_earthquake_occurrences_resolved",
                "(\"Status\" <> 'Resolved') OR (\"MagnitudeResult\" IS NOT NULL AND \"CountResult\" IS NOT NULL " +
                "AND \"ObservedMaximumMagnitude\" IS NOT NULL AND \"ObservedCount\" IS NOT NULL " +
                "AND \"ObservedAt\" IS NOT NULL AND \"EvidenceJson\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
            t.HasCheckConstraint("ck_natural_earthquake_occurrences_observation",
                "(\"ObservedMaximumMagnitude\" IS NULL) = (\"ObservedCount\" IS NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Provider).HasMaxLength(NaturalMarketLimits.MaximumProviderLength).IsRequired();
        b.Property(x => x.CountryCode).HasMaxLength(NaturalMarketLimits.MaximumCountryCodeLength).IsRequired();
        b.Property(x => x.MagnitudeThresholdSource).HasConversion<string>().HasMaxLength(30).IsRequired();
        b.Property(x => x.CountThresholdSource).HasConversion<string>().HasMaxLength(30).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        b.Property(x => x.GeoVersion).HasMaxLength(NaturalMarketLimits.MaximumGeoVersionLength).IsRequired();
        b.Property(x => x.MinimumMagnitude).HasColumnType("numeric");
        b.Property(x => x.ObservedMaximumMagnitude).HasColumnType("numeric");
        b.Property(x => x.MonthlyMaximumMagnitudesJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.MonthlyCountsJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.EvidenceJson).HasColumnType("jsonb");
        b.Property(x => x.MagnitudeTriggerEventId).HasMaxLength(NaturalMarketLimits.MaximumExternalIdLength);
        b.Property(x => x.SourceUrl).HasMaxLength(NaturalMarketLimits.MaximumUrlLength);
        b.Property(x => x.VerificationSourceUrl).HasMaxLength(NaturalMarketLimits.MaximumUrlLength);
        b.Property(x => x.LastError).HasMaxLength(NaturalMarketLimits.MaximumErrorLength);
        b.HasIndex(x => new { x.Provider, x.CountryCode, x.PeriodStart }).IsUnique();
        b.HasIndex(x => new { x.Status, x.PeriodEnd });
        b.HasIndex(x => new { x.Status, x.NextAttemptAt });
        b.HasIndex(x => x.PredictionEventId).IsUnique().HasFilter("\"PredictionEventId\" IS NOT NULL");
        b.HasOne<PredictionEvent>().WithMany().HasForeignKey(x => x.PredictionEventId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class NaturalEarthquakeMarketConfiguration : IEntityTypeConfiguration<NaturalEarthquakeMarket>
{
    public void Configure(EntityTypeBuilder<NaturalEarthquakeMarket> b)
    {
        b.ToTable("natural_earthquake_markets", t =>
        {
            t.HasCheckConstraint("ck_natural_earthquake_markets_resolved",
                "(\"ResolutionId\" IS NULL) = (\"ResolvedAt\" IS NULL)");
            t.HasCheckConstraint("ck_natural_earthquake_markets_result",
                "(\"ResolutionId\" IS NULL) = (\"Result\" IS NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(40).IsRequired();
        b.HasIndex(x => x.MarketId).IsUnique();
        b.HasIndex(x => new { x.OccurrenceId, x.Kind }).IsUnique();
        b.HasIndex(x => x.ResolutionId).IsUnique().HasFilter("\"ResolutionId\" IS NOT NULL");
        b.HasOne<NaturalEarthquakeOccurrence>().WithMany().HasForeignKey(x => x.OccurrenceId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Market>().WithOne().HasForeignKey<NaturalEarthquakeMarket>(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MarketResolution>().WithMany().HasForeignKey(x => x.ResolutionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class NaturalWeatherOccurrenceConfiguration : IEntityTypeConfiguration<NaturalWeatherOccurrence>
{
    public void Configure(EntityTypeBuilder<NaturalWeatherOccurrence> b)
    {
        b.ToTable("natural_weather_occurrences", t =>
        {
            t.HasCheckConstraint("ck_natural_weather_occurrences_day", "\"LocalDayStart\" < \"LocalDayEnd\"");
            t.HasCheckConstraint("ck_natural_weather_occurrences_thresholds",
                "\"MaximumThresholdCelsius\" BETWEEN -95 AND 65 AND \"MinimumThresholdCelsius\" BETWEEN -95 AND 65");
            t.HasCheckConstraint("ck_natural_weather_occurrences_forecast",
                "\"ForecastMinimumCelsius\" <= \"ForecastMaximumCelsius\"");
            t.HasCheckConstraint("ck_natural_weather_occurrences_probability",
                "\"MaximumRawProbabilityBps\" BETWEEN 0 AND 10000 AND \"MinimumRawProbabilityBps\" BETWEEN 0 AND 10000 " +
                "AND \"MaximumBaseProbabilityBps\" BETWEEN 1 AND 9999 AND \"MinimumBaseProbabilityBps\" BETWEEN 1 AND 9999");
            // A fallback probability must always carry the reason it was used, and only a fallback may carry one; it is
            // never a successful reading.
            t.HasCheckConstraint("ck_natural_weather_occurrences_fallback",
                "(\"ProbabilitySource\" = 'Fallback') = (\"FallbackReason\" <> 'None')");
            t.HasCheckConstraint("ck_natural_weather_occurrences_members", "\"EnsembleMembers\" >= 0");
            t.HasCheckConstraint("ck_natural_weather_occurrences_attempts", "\"Attempts\" >= 0");
            t.HasCheckConstraint("ck_natural_weather_occurrences_retry",
                "\"NextAttemptAt\" IS NULL OR \"LastAttemptAt\" IS NOT NULL");
            t.HasCheckConstraint("ck_natural_weather_occurrences_markets",
                "\"PredictionEventId\" IS NOT NULL AND \"MarketsCreatedAt\" IS NOT NULL");
            t.HasCheckConstraint("ck_natural_weather_occurrences_actual",
                "(\"ActualMaximumCelsius\" IS NULL) = (\"ActualMinimumCelsius\" IS NULL)");
            t.HasCheckConstraint("ck_natural_weather_occurrences_resolved",
                "(\"Status\" <> 'Resolved') OR (\"MaximumResult\" IS NOT NULL AND \"MinimumResult\" IS NOT NULL " +
                "AND \"ActualMaximumCelsius\" IS NOT NULL AND \"ActualMinimumCelsius\" IS NOT NULL " +
                "AND \"ActualObservedAt\" IS NOT NULL AND \"EvidenceJson\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
            t.HasCheckConstraint("ck_natural_weather_occurrences_unit", "\"TemperatureUnit\" = 'celsius'");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Provider).HasMaxLength(NaturalMarketLimits.MaximumProviderLength).IsRequired();
        b.Property(x => x.CityCode).HasMaxLength(NaturalMarketLimits.MaximumCityCodeLength).IsRequired();
        b.Property(x => x.TimeZoneId).HasMaxLength(NaturalMarketLimits.MaximumTimeZoneLength).IsRequired();
        b.Property(x => x.TemperatureUnit).HasMaxLength(20).IsRequired();
        b.Property(x => x.CellSelection).HasMaxLength(20).IsRequired();
        b.Property(x => x.EnsembleModel).HasMaxLength(40).IsRequired();
        b.Property(x => x.ProbabilitySource).HasConversion<string>().HasMaxLength(30).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        b.Property(x => x.Latitude).HasPrecision(9, 6);
        b.Property(x => x.Longitude).HasPrecision(9, 6);
        b.Property(x => x.Elevation).HasPrecision(8, 2);
        // Provider readings keep their own precision: settlement compares the unrounded value against the threshold.
        b.Property(x => x.ForecastMaximumCelsius).HasPrecision(8, 4);
        b.Property(x => x.ForecastMinimumCelsius).HasPrecision(8, 4);
        b.Property(x => x.ActualMaximumCelsius).HasPrecision(8, 4);
        b.Property(x => x.ActualMinimumCelsius).HasPrecision(8, 4);
        b.Property(x => x.FallbackReason).HasConversion<string>().HasMaxLength(40).IsRequired();
        b.Property(x => x.FallbackDetail).HasMaxLength(NaturalMarketLimits.MaximumNoteLength);
        b.Property(x => x.ForecastSourceUrl).HasMaxLength(NaturalMarketLimits.MaximumUrlLength);
        b.Property(x => x.EnsembleSourceUrl).HasMaxLength(NaturalMarketLimits.MaximumUrlLength);
        b.Property(x => x.SettlementSourceUrl).HasMaxLength(NaturalMarketLimits.MaximumUrlLength);
        b.Property(x => x.VerificationSourceUrl).HasMaxLength(NaturalMarketLimits.MaximumUrlLength);
        b.Property(x => x.EvidenceJson).HasColumnType("jsonb");
        b.Property(x => x.LastError).HasMaxLength(NaturalMarketLimits.MaximumErrorLength);
        b.HasIndex(x => new { x.Provider, x.CityCode, x.TargetDate }).IsUnique();
        b.HasIndex(x => new { x.Status, x.LocalDayEnd });
        b.HasIndex(x => new { x.Status, x.NextAttemptAt });
        b.HasIndex(x => x.PredictionEventId).IsUnique().HasFilter("\"PredictionEventId\" IS NOT NULL");
        b.HasOne<PredictionEvent>().WithMany().HasForeignKey(x => x.PredictionEventId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class NaturalWeatherMarketConfiguration : IEntityTypeConfiguration<NaturalWeatherMarket>
{
    public void Configure(EntityTypeBuilder<NaturalWeatherMarket> b)
    {
        b.ToTable("natural_weather_markets", t =>
        {
            t.HasCheckConstraint("ck_natural_weather_markets_resolved",
                "(\"ResolutionId\" IS NULL) = (\"ResolvedAt\" IS NULL)");
            t.HasCheckConstraint("ck_natural_weather_markets_result",
                "(\"ResolutionId\" IS NULL) = (\"Result\" IS NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(40).IsRequired();
        b.HasIndex(x => x.MarketId).IsUnique();
        b.HasIndex(x => new { x.OccurrenceId, x.Kind }).IsUnique();
        b.HasIndex(x => x.ResolutionId).IsUnique().HasFilter("\"ResolutionId\" IS NOT NULL");
        b.HasOne<NaturalWeatherOccurrence>().WithMany().HasForeignKey(x => x.OccurrenceId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Market>().WithOne().HasForeignKey<NaturalWeatherMarket>(x => x.MarketId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MarketResolution>().WithMany().HasForeignKey(x => x.ResolutionId).OnDelete(DeleteBehavior.Restrict);
    }
}
