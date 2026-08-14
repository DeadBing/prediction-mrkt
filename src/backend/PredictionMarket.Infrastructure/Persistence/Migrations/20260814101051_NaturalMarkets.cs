using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NaturalMarkets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "natural_earthquake_countries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    NameEn = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    NameRu = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    LocativePhraseRu = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_natural_earthquake_countries", x => x.Id);
                    table.CheckConstraint("ck_natural_earthquake_countries_code", "char_length(\"Code\") = 2");
                });

            migrationBuilder.CreateTable(
                name: "natural_earthquake_ingestions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    WindowStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WindowEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    MinimumMagnitude = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    GeoVersion = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    EventsStored = table.Column<int>(type: "integer", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastSuccessAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_natural_earthquake_ingestions", x => x.Id);
                    table.CheckConstraint("ck_natural_earthquake_ingestions_attempts", "\"Attempts\" >= 0");
                    table.CheckConstraint("ck_natural_earthquake_ingestions_completed", "\"CompletedAt\" IS NULL OR (\"LastSuccessAt\" IS NOT NULL AND \"CompletedAt\" >= \"WindowEnd\")");
                    table.CheckConstraint("ck_natural_earthquake_ingestions_events", "\"EventsStored\" >= 0");
                    table.CheckConstraint("ck_natural_earthquake_ingestions_retry", "\"NextAttemptAt\" IS NULL OR \"LastAttemptAt\" IS NOT NULL");
                    table.CheckConstraint("ck_natural_earthquake_ingestions_window", "\"WindowStart\" < \"WindowEnd\"");
                });

            migrationBuilder.CreateTable(
                name: "natural_earthquake_observations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ExternalId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CountryCode = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Magnitude = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    Latitude = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: false),
                    Longitude = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: false),
                    DepthKm = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: true),
                    Place = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SourceUpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    GeoVersion = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_natural_earthquake_observations", x => x.Id);
                    table.CheckConstraint("ck_natural_earthquake_observations_latitude", "\"Latitude\" BETWEEN -90 AND 90");
                    table.CheckConstraint("ck_natural_earthquake_observations_longitude", "\"Longitude\" BETWEEN -180 AND 180");
                    table.CheckConstraint("ck_natural_earthquake_observations_magnitude", "\"Magnitude\" BETWEEN -2 AND 12");
                });

            migrationBuilder.CreateTable(
                name: "natural_earthquake_occurrences",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CountryCode = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    PeriodStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PeriodEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CalculatedMagnitude = table.Column<int>(type: "integer", nullable: false),
                    CalculatedCount = table.Column<int>(type: "integer", nullable: false),
                    MagnitudeRawProbabilityBps = table.Column<int>(type: "integer", nullable: false),
                    MagnitudeBaseProbabilityBps = table.Column<int>(type: "integer", nullable: false),
                    CountRawProbabilityBps = table.Column<int>(type: "integer", nullable: false),
                    CountBaseProbabilityBps = table.Column<int>(type: "integer", nullable: false),
                    MagnitudeThresholdSource = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    CountThresholdSource = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    HistoryStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    HistoryEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    HistoryMonths = table.Column<int>(type: "integer", nullable: false),
                    MinimumMagnitude = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    GeoVersion = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    MonthlyMaximumMagnitudesJson = table.Column<string>(type: "jsonb", nullable: false),
                    MonthlyCountsJson = table.Column<string>(type: "jsonb", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    PredictionEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    MagnitudeConditionMetAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    MagnitudeTriggerEventId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CountConditionMetAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ObservedMaximumMagnitude = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                    ObservedCount = table.Column<int>(type: "integer", nullable: true),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    MagnitudeResult = table.Column<bool>(type: "boolean", nullable: true),
                    CountResult = table.Column<bool>(type: "boolean", nullable: true),
                    EvidenceJson = table.Column<string>(type: "jsonb", nullable: true),
                    SourceUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    VerificationSourceUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    MarketsCreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_natural_earthquake_occurrences", x => x.Id);
                    table.CheckConstraint("ck_natural_earthquake_occurrences_attempts", "\"Attempts\" >= 0");
                    table.CheckConstraint("ck_natural_earthquake_occurrences_history", "\"HistoryStart\" < \"HistoryEnd\" AND \"HistoryEnd\" <= \"PeriodStart\" AND \"HistoryMonths\" >= 1");
                    table.CheckConstraint("ck_natural_earthquake_occurrences_markets", "\"PredictionEventId\" IS NOT NULL AND \"MarketsCreatedAt\" IS NOT NULL");
                    table.CheckConstraint("ck_natural_earthquake_occurrences_observation", "(\"ObservedMaximumMagnitude\" IS NULL) = (\"ObservedCount\" IS NULL)");
                    table.CheckConstraint("ck_natural_earthquake_occurrences_period", "\"PeriodStart\" < \"PeriodEnd\"");
                    table.CheckConstraint("ck_natural_earthquake_occurrences_probability", "\"MagnitudeRawProbabilityBps\" BETWEEN 0 AND 10000 AND \"CountRawProbabilityBps\" BETWEEN 0 AND 10000 AND \"MagnitudeBaseProbabilityBps\" BETWEEN 1 AND 9999 AND \"CountBaseProbabilityBps\" BETWEEN 1 AND 9999");
                    table.CheckConstraint("ck_natural_earthquake_occurrences_resolved", "(\"Status\" <> 'Resolved') OR (\"MagnitudeResult\" IS NOT NULL AND \"CountResult\" IS NOT NULL AND \"ObservedMaximumMagnitude\" IS NOT NULL AND \"ObservedCount\" IS NOT NULL AND \"ObservedAt\" IS NOT NULL AND \"EvidenceJson\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
                    table.CheckConstraint("ck_natural_earthquake_occurrences_retry", "\"NextAttemptAt\" IS NULL OR \"LastAttemptAt\" IS NOT NULL");
                    table.CheckConstraint("ck_natural_earthquake_occurrences_thresholds", "\"CalculatedMagnitude\" BETWEEN 1 AND 12 AND \"CalculatedCount\" >= 1");
                    table.ForeignKey(
                        name: "FK_natural_earthquake_occurrences_events_PredictionEventId",
                        column: x => x.PredictionEventId,
                        principalTable: "events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "natural_weather_cities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CityNameEn = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    CityNameRu = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    LocativePhraseRu = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    CountryNameEn = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    CountryNameRu = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    CountryCode = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    OpenMeteoLocationId = table.Column<long>(type: "bigint", nullable: true),
                    Latitude = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: false),
                    Longitude = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: false),
                    Elevation = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: false),
                    TimeZoneId = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_natural_weather_cities", x => x.Id);
                    table.CheckConstraint("ck_natural_weather_cities_elevation", "\"Elevation\" BETWEEN -500 AND 9000");
                    table.CheckConstraint("ck_natural_weather_cities_latitude", "\"Latitude\" BETWEEN -90 AND 90");
                    table.CheckConstraint("ck_natural_weather_cities_location_id", "\"OpenMeteoLocationId\" IS NULL OR \"OpenMeteoLocationId\" > 0");
                    table.CheckConstraint("ck_natural_weather_cities_longitude", "\"Longitude\" BETWEEN -180 AND 180");
                });

            migrationBuilder.CreateTable(
                name: "natural_weather_occurrences",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CityCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    TargetDate = table.Column<DateOnly>(type: "date", nullable: false),
                    TimeZoneId = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    LocalDayStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LocalDayEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Latitude = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: false),
                    Longitude = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: false),
                    Elevation = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: false),
                    TemperatureUnit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CellSelection = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EnsembleModel = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ForecastMaximumCelsius = table.Column<decimal>(type: "numeric(8,4)", precision: 8, scale: 4, nullable: false),
                    ForecastMinimumCelsius = table.Column<decimal>(type: "numeric(8,4)", precision: 8, scale: 4, nullable: false),
                    MaximumThresholdCelsius = table.Column<int>(type: "integer", nullable: false),
                    MinimumThresholdCelsius = table.Column<int>(type: "integer", nullable: false),
                    MaximumRawProbabilityBps = table.Column<int>(type: "integer", nullable: false),
                    MaximumBaseProbabilityBps = table.Column<int>(type: "integer", nullable: false),
                    MinimumRawProbabilityBps = table.Column<int>(type: "integer", nullable: false),
                    MinimumBaseProbabilityBps = table.Column<int>(type: "integer", nullable: false),
                    ProbabilitySource = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    FallbackReason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    FallbackDetail = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    EnsembleMembers = table.Column<int>(type: "integer", nullable: false),
                    ForecastSourceUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    EnsembleSourceUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    SettlementSourceUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    VerificationSourceUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    PredictionEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActualMaximumCelsius = table.Column<decimal>(type: "numeric(8,4)", precision: 8, scale: 4, nullable: true),
                    ActualMinimumCelsius = table.Column<decimal>(type: "numeric(8,4)", precision: 8, scale: 4, nullable: true),
                    ActualObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    MaximumResult = table.Column<bool>(type: "boolean", nullable: true),
                    MinimumResult = table.Column<bool>(type: "boolean", nullable: true),
                    EvidenceJson = table.Column<string>(type: "jsonb", nullable: true),
                    MarketsCreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_natural_weather_occurrences", x => x.Id);
                    table.CheckConstraint("ck_natural_weather_occurrences_actual", "(\"ActualMaximumCelsius\" IS NULL) = (\"ActualMinimumCelsius\" IS NULL)");
                    table.CheckConstraint("ck_natural_weather_occurrences_attempts", "\"Attempts\" >= 0");
                    table.CheckConstraint("ck_natural_weather_occurrences_day", "\"LocalDayStart\" < \"LocalDayEnd\"");
                    table.CheckConstraint("ck_natural_weather_occurrences_fallback", "(\"ProbabilitySource\" = 'Fallback') = (\"FallbackReason\" <> 'None')");
                    table.CheckConstraint("ck_natural_weather_occurrences_forecast", "\"ForecastMinimumCelsius\" <= \"ForecastMaximumCelsius\"");
                    table.CheckConstraint("ck_natural_weather_occurrences_markets", "\"PredictionEventId\" IS NOT NULL AND \"MarketsCreatedAt\" IS NOT NULL");
                    table.CheckConstraint("ck_natural_weather_occurrences_members", "\"EnsembleMembers\" >= 0");
                    table.CheckConstraint("ck_natural_weather_occurrences_probability", "\"MaximumRawProbabilityBps\" BETWEEN 0 AND 10000 AND \"MinimumRawProbabilityBps\" BETWEEN 0 AND 10000 AND \"MaximumBaseProbabilityBps\" BETWEEN 1 AND 9999 AND \"MinimumBaseProbabilityBps\" BETWEEN 1 AND 9999");
                    table.CheckConstraint("ck_natural_weather_occurrences_resolved", "(\"Status\" <> 'Resolved') OR (\"MaximumResult\" IS NOT NULL AND \"MinimumResult\" IS NOT NULL AND \"ActualMaximumCelsius\" IS NOT NULL AND \"ActualMinimumCelsius\" IS NOT NULL AND \"ActualObservedAt\" IS NOT NULL AND \"EvidenceJson\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
                    table.CheckConstraint("ck_natural_weather_occurrences_retry", "\"NextAttemptAt\" IS NULL OR \"LastAttemptAt\" IS NOT NULL");
                    table.CheckConstraint("ck_natural_weather_occurrences_thresholds", "\"MaximumThresholdCelsius\" BETWEEN -95 AND 65 AND \"MinimumThresholdCelsius\" BETWEEN -95 AND 65");
                    table.CheckConstraint("ck_natural_weather_occurrences_unit", "\"TemperatureUnit\" = 'celsius'");
                    table.ForeignKey(
                        name: "FK_natural_weather_occurrences_events_PredictionEventId",
                        column: x => x.PredictionEventId,
                        principalTable: "events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "natural_earthquake_markets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OccurrenceId = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ResolutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Result = table.Column<bool>(type: "boolean", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_natural_earthquake_markets", x => x.Id);
                    table.CheckConstraint("ck_natural_earthquake_markets_resolved", "(\"ResolutionId\" IS NULL) = (\"ResolvedAt\" IS NULL)");
                    table.CheckConstraint("ck_natural_earthquake_markets_result", "(\"ResolutionId\" IS NULL) = (\"Result\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_natural_earthquake_markets_market_resolutions_ResolutionId",
                        column: x => x.ResolutionId,
                        principalTable: "market_resolutions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_natural_earthquake_markets_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_natural_earthquake_markets_natural_earthquake_occurrences_O~",
                        column: x => x.OccurrenceId,
                        principalTable: "natural_earthquake_occurrences",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "natural_weather_markets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OccurrenceId = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ResolutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Result = table.Column<bool>(type: "boolean", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_natural_weather_markets", x => x.Id);
                    table.CheckConstraint("ck_natural_weather_markets_resolved", "(\"ResolutionId\" IS NULL) = (\"ResolvedAt\" IS NULL)");
                    table.CheckConstraint("ck_natural_weather_markets_result", "(\"ResolutionId\" IS NULL) = (\"Result\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_natural_weather_markets_market_resolutions_ResolutionId",
                        column: x => x.ResolutionId,
                        principalTable: "market_resolutions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_natural_weather_markets_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_natural_weather_markets_natural_weather_occurrences_Occurre~",
                        column: x => x.OccurrenceId,
                        principalTable: "natural_weather_occurrences",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_countries_Code",
                table: "natural_earthquake_countries",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_countries_IsActive_SortOrder",
                table: "natural_earthquake_countries",
                columns: new[] { "IsActive", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_ingestions_Provider_CompletedAt",
                table: "natural_earthquake_ingestions",
                columns: new[] { "Provider", "CompletedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_ingestions_Provider_WindowStart_GeoVersi~",
                table: "natural_earthquake_ingestions",
                columns: new[] { "Provider", "WindowStart", "GeoVersion", "MinimumMagnitude" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_markets_MarketId",
                table: "natural_earthquake_markets",
                column: "MarketId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_markets_OccurrenceId_Kind",
                table: "natural_earthquake_markets",
                columns: new[] { "OccurrenceId", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_markets_ResolutionId",
                table: "natural_earthquake_markets",
                column: "ResolutionId",
                unique: true,
                filter: "\"ResolutionId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_observations_OccurredAt",
                table: "natural_earthquake_observations",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_observations_Provider_CountryCode_Occurr~",
                table: "natural_earthquake_observations",
                columns: new[] { "Provider", "CountryCode", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_observations_Provider_ExternalId",
                table: "natural_earthquake_observations",
                columns: new[] { "Provider", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_occurrences_PredictionEventId",
                table: "natural_earthquake_occurrences",
                column: "PredictionEventId",
                unique: true,
                filter: "\"PredictionEventId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_occurrences_Provider_CountryCode_PeriodS~",
                table: "natural_earthquake_occurrences",
                columns: new[] { "Provider", "CountryCode", "PeriodStart" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_occurrences_Status_NextAttemptAt",
                table: "natural_earthquake_occurrences",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_natural_earthquake_occurrences_Status_PeriodEnd",
                table: "natural_earthquake_occurrences",
                columns: new[] { "Status", "PeriodEnd" });

            migrationBuilder.CreateIndex(
                name: "IX_natural_weather_cities_Code",
                table: "natural_weather_cities",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_natural_weather_cities_IsActive_SortOrder",
                table: "natural_weather_cities",
                columns: new[] { "IsActive", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_natural_weather_markets_MarketId",
                table: "natural_weather_markets",
                column: "MarketId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_natural_weather_markets_OccurrenceId_Kind",
                table: "natural_weather_markets",
                columns: new[] { "OccurrenceId", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_natural_weather_markets_ResolutionId",
                table: "natural_weather_markets",
                column: "ResolutionId",
                unique: true,
                filter: "\"ResolutionId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_natural_weather_occurrences_PredictionEventId",
                table: "natural_weather_occurrences",
                column: "PredictionEventId",
                unique: true,
                filter: "\"PredictionEventId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_natural_weather_occurrences_Provider_CityCode_TargetDate",
                table: "natural_weather_occurrences",
                columns: new[] { "Provider", "CityCode", "TargetDate" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_natural_weather_occurrences_Status_LocalDayEnd",
                table: "natural_weather_occurrences",
                columns: new[] { "Status", "LocalDayEnd" });

            migrationBuilder.CreateIndex(
                name: "IX_natural_weather_occurrences_Status_NextAttemptAt",
                table: "natural_weather_occurrences",
                columns: new[] { "Status", "NextAttemptAt" });

            SeedEarthquakeCountries(migrationBuilder);
            SeedWeatherCities(migrationBuilder);
        }

        /// <summary>
        /// The MVP earthquake countries. Every one is active because a country only produces a market when the
        /// boundary dataset can classify it and its history yields a meaningful threshold; all sixteen are in the
        /// dataset. The Russian locative phrase is stored because it cannot be derived from the nominative name,
        /// and because the preposition itself differs (compare «в Японии» with «на Филиппинах»).
        /// </summary>
        private static void SeedEarthquakeCountries(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "natural_earthquake_countries",
                columns: new[] { "Id", "Code", "NameEn", "NameRu", "LocativePhraseRu", "IsActive", "SortOrder", "CreatedAt", "UpdatedAt" },
                values: new object[,]
                {
                    { new Guid("5b38aa4c-da98-5af7-8cdf-9caf97f714ce"), "JP", "Japan", "Япония", "в Японии", true, 1, SeedInstant, SeedInstant },
                    { new Guid("89ea615a-8846-5d2c-8374-17d935253fb8"), "ID", "Indonesia", "Индонезия", "в Индонезии", true, 2, SeedInstant, SeedInstant },
                    { new Guid("10d44f9a-61f5-5413-9d3f-fdaf148deb5c"), "CL", "Chile", "Чили", "в Чили", true, 3, SeedInstant, SeedInstant },
                    { new Guid("919f8091-3e1b-5415-973c-b1cc8b738080"), "MX", "Mexico", "Мексика", "в Мексике", true, 4, SeedInstant, SeedInstant },
                    { new Guid("491a2926-526b-593e-810f-27229baffb8f"), "TR", "Turkey", "Турция", "в Турции", true, 5, SeedInstant, SeedInstant },
                    { new Guid("30759fa5-a4bc-5486-843f-34c46101e0b0"), "PH", "Philippines", "Филиппины", "на Филиппинах", true, 6, SeedInstant, SeedInstant },
                    { new Guid("edba235d-6e83-5a2c-8a28-cea24f3ddc5f"), "US", "United States", "США", "в США", true, 7, SeedInstant, SeedInstant },
                    { new Guid("b3c0e62c-7e46-5f06-b8c5-3530b37c848a"), "PE", "Peru", "Перу", "в Перу", true, 8, SeedInstant, SeedInstant },
                    { new Guid("3005183e-9a95-562f-842c-fb889caa8366"), "CN", "China", "Китай", "в Китае", true, 9, SeedInstant, SeedInstant },
                    { new Guid("b9605774-5f97-5044-b17e-d59d25a7876f"), "IR", "Iran", "Иран", "в Иране", true, 10, SeedInstant, SeedInstant },
                    { new Guid("19af511e-75e9-5b81-a840-433ee5a0e449"), "GR", "Greece", "Греция", "в Греции", true, 11, SeedInstant, SeedInstant },
                    { new Guid("bb4022f3-a412-5de3-bf8f-66d3793fa206"), "IT", "Italy", "Италия", "в Италии", true, 12, SeedInstant, SeedInstant },
                    { new Guid("3bc4370a-f291-559b-a239-8f8d2b211751"), "NZ", "New Zealand", "Новая Зеландия", "в Новой Зеландии", true, 13, SeedInstant, SeedInstant },
                    { new Guid("4eb2c790-876a-52ef-b88c-54bda5422666"), "EC", "Ecuador", "Эквадор", "в Эквадоре", true, 14, SeedInstant, SeedInstant },
                    { new Guid("59bd8868-682f-5e55-b787-a464983379ca"), "IN", "India", "Индия", "в Индии", true, 15, SeedInstant, SeedInstant },
                    { new Guid("db960331-bdd8-5a76-86ec-2b0d21140470"), "NP", "Nepal", "Непал", "в Непале", true, 16, SeedInstant, SeedInstant }
                });
        }

        /// <summary>
        /// The twenty capitals from the requirement. Only four are active for the first release; the rest exist so an
        /// administrator can switch a city on without a deployment. Coordinates, elevation and time zone come from the
        /// Open-Meteo geocoding source and are frozen here: creation and settlement must read the same grid cell.
        /// </summary>
        private static void SeedWeatherCities(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "natural_weather_cities",
                columns: new[]
                {
                    "Id", "Code", "CityNameEn", "CityNameRu", "LocativePhraseRu", "CountryNameEn", "CountryNameRu",
                    "CountryCode", "OpenMeteoLocationId", "Latitude", "Longitude", "Elevation", "TimeZoneId", "IsActive",
                    "SortOrder", "CreatedAt", "UpdatedAt"
                },
                values: new object[,]
                {
                    { new Guid("03dc5a28-1ebf-5dfa-b65f-5dac458a392c"), "beijing", "Beijing", "Пекин", "в Пекине", "China", "Китай", "CN", 1816670L, 39.9075m, 116.39723m, 49.0m, "Asia/Shanghai", true, 1, SeedInstant, SeedInstant },
                    { new Guid("42b93aa7-23c0-5e0a-b9ba-87975a58627e"), "new-delhi", "New Delhi", "Нью-Дели", "в Нью-Дели", "India", "Индия", "IN", 1261481L, 28.62137m, 77.2148m, 211.0m, "Asia/Kolkata", false, 2, SeedInstant, SeedInstant },
                    { new Guid("ef40097f-9b96-542a-a409-8fba3a191921"), "washington-dc", "Washington, D.C.", "Вашингтон", "в Вашингтоне", "United States", "США", "US", 4140963L, 38.89511m, -77.03637m, 7.0m, "America/New_York", true, 3, SeedInstant, SeedInstant },
                    { new Guid("5804e1c3-06e6-5175-a6df-a4e7d2f4a39e"), "jakarta", "Jakarta", "Джакарта", "в Джакарте", "Indonesia", "Индонезия", "ID", 1642911L, -6.21462m, 106.84513m, 16.0m, "Asia/Jakarta", false, 4, SeedInstant, SeedInstant },
                    { new Guid("66c1fa5c-573d-53a7-ba6a-9a9a91452421"), "islamabad", "Islamabad", "Исламабад", "в Исламабаде", "Pakistan", "Пакистан", "PK", 1176615L, 33.72148m, 73.04329m, 579.0m, "Asia/Karachi", false, 5, SeedInstant, SeedInstant },
                    { new Guid("22a39844-49a9-5b49-b8f7-1354716fd285"), "abuja", "Abuja", "Абуджа", "в Абудже", "Nigeria", "Нигерия", "NG", 2352778L, 9.05785m, 7.49508m, 476.0m, "Africa/Lagos", false, 6, SeedInstant, SeedInstant },
                    { new Guid("4d32a6b0-8208-5317-b830-5a56a60b1311"), "brasilia", "Brasília", "Бразилиа", "в Бразилиа", "Brazil", "Бразилия", "BR", 3469058L, -15.77972m, -47.92972m, 1136.0m, "America/Sao_Paulo", false, 7, SeedInstant, SeedInstant },
                    { new Guid("2bee5355-db2f-50fb-a142-92940619d4ee"), "dhaka", "Dhaka", "Дакка", "в Дакке", "Bangladesh", "Бангладеш", "BD", 1185241L, 23.7104m, 90.40744m, 23.0m, "Asia/Dhaka", false, 8, SeedInstant, SeedInstant },
                    { new Guid("47a9f42f-8a08-56ff-9922-a83f6fde81a3"), "moscow", "Moscow", "Москва", "в Москве", "Russia", "Россия", "RU", 524901L, 55.75204m, 37.61781m, 155.0m, "Europe/Moscow", false, 9, SeedInstant, SeedInstant },
                    { new Guid("83a7ec5c-d3ab-5575-ae86-f989736d32cd"), "mexico-city", "Mexico City", "Мехико", "в Мехико", "Mexico", "Мексика", "MX", 3530597L, 19.42847m, -99.12766m, 2240.0m, "America/Mexico_City", false, 10, SeedInstant, SeedInstant },
                    { new Guid("36f45ea3-f031-5bec-8ef0-0c0f495bd41b"), "tokyo", "Tokyo", "Токио", "в Токио", "Japan", "Япония", "JP", 1850147L, 35.6895m, 139.69171m, 44.0m, "Asia/Tokyo", true, 11, SeedInstant, SeedInstant },
                    { new Guid("f2930f56-b7b3-5689-b9f3-cae2b4e9fd91"), "manila", "Manila", "Манила", "в Маниле", "Philippines", "Филиппины", "PH", 1701668L, 14.6042m, 120.9822m, 13.0m, "Asia/Manila", false, 12, SeedInstant, SeedInstant },
                    { new Guid("fe1ef51b-269b-570b-b1e2-11ccf65306bc"), "addis-ababa", "Addis Ababa", "Аддис-Абеба", "в Аддис-Абебе", "Ethiopia", "Эфиопия", "ET", 344979L, 9.02497m, 38.74689m, 2405.0m, "Africa/Addis_Ababa", false, 13, SeedInstant, SeedInstant },
                    { new Guid("55044dc3-169d-5463-bd55-1a956ad86da2"), "cairo", "Cairo", "Каир", "в Каире", "Egypt", "Египет", "EG", 360630L, 30.06263m, 31.24967m, 23.0m, "Africa/Cairo", false, 14, SeedInstant, SeedInstant },
                    { new Guid("6972ca29-79c3-554a-b8c3-c065bd593084"), "hanoi", "Hanoi", "Ханой", "в Ханое", "Vietnam", "Вьетнам", "VN", 1581130L, 21.0245m, 105.84117m, 10.0m, "Asia/Bangkok", false, 15, SeedInstant, SeedInstant },
                    { new Guid("4d2ba415-6669-572d-97e5-37a8e4ad71d0"), "kinshasa", "Kinshasa", "Киншаса", "в Киншасе", "DR Congo", "ДР Конго", "CD", 2314302L, -4.32758m, 15.31357m, 281.0m, "Africa/Kinshasa", false, 16, SeedInstant, SeedInstant },
                    { new Guid("e87f935d-b537-537e-90aa-900673d76352"), "ankara", "Ankara", "Анкара", "в Анкаре", "Turkey", "Турция", "TR", 323786L, 39.91987m, 32.85427m, 850.0m, "Europe/Istanbul", false, 17, SeedInstant, SeedInstant },
                    { new Guid("9943f4a0-a764-569a-8a1e-524e5cf5e772"), "tehran", "Tehran", "Тегеран", "в Тегеране", "Iran", "Иран", "IR", 112931L, 35.69439m, 51.42151m, 1178.0m, "Asia/Tehran", false, 18, SeedInstant, SeedInstant },
                    { new Guid("eed05527-1de3-51e9-bcf5-e522974c94ea"), "berlin", "Berlin", "Берлин", "в Берлине", "Germany", "Германия", "DE", 2950159L, 52.52437m, 13.41053m, 74.0m, "Europe/Berlin", true, 19, SeedInstant, SeedInstant },
                    { new Guid("b5c25a8e-f244-5024-8519-97b9e750ecca"), "bangkok", "Bangkok", "Бангкок", "в Бангкоке", "Thailand", "Таиланд", "TH", 1609350L, 13.75398m, 100.50144m, 12.0m, "Asia/Bangkok", false, 20, SeedInstant, SeedInstant }
                });
        }

        /// <summary>
        /// A fixed instant so re-applying the migration on a fresh database always produces byte-identical seed rows.
        /// </summary>
        private static readonly DateTimeOffset SeedInstant = new(2026, 8, 14, 0, 0, 0, TimeSpan.Zero);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Rolling back would drop the occurrence rows that explain published earthquake and temperature markets,
            // and would leave markets and resolutions behind carrying template and method values an older binary
            // cannot deserialise. There is no safe way to restore that, so the rollback fails closed instead.
            migrationBuilder.Sql("""
                DO $$
                DECLARE affected bigint;
                BEGIN
                    SELECT count(*) INTO affected FROM markets
                    WHERE "Template" IN ('NaturalEarthquake', 'NaturalWeather');
                    IF affected > 0 THEN
                        RAISE EXCEPTION
                            'Cannot roll back NaturalMarkets: % published natural market(s) exist. Settle or cancel them and remove their rows before rolling back, otherwise their published economics lose the occurrence data that explains them.', affected;
                    END IF;
                END $$;
                """);

            migrationBuilder.DropTable(
                name: "natural_earthquake_countries");

            migrationBuilder.DropTable(
                name: "natural_earthquake_ingestions");

            migrationBuilder.DropTable(
                name: "natural_earthquake_markets");

            migrationBuilder.DropTable(
                name: "natural_earthquake_observations");

            migrationBuilder.DropTable(
                name: "natural_weather_cities");

            migrationBuilder.DropTable(
                name: "natural_weather_markets");

            migrationBuilder.DropTable(
                name: "natural_earthquake_occurrences");

            migrationBuilder.DropTable(
                name: "natural_weather_occurrences");
        }
    }
}
