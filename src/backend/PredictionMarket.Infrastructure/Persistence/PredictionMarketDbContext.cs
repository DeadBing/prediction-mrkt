using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;

namespace PredictionMarket.Infrastructure.Persistence;

public sealed class PredictionMarketDbContext(DbContextOptions<PredictionMarketDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<UserExternalLogin> UserExternalLogins => Set<UserExternalLogin>();
    public DbSet<UserProfile> UserProfiles => Set<UserProfile>();
    public DbSet<WhiteLabel> WhiteLabels => Set<WhiteLabel>();
    public DbSet<ColorScheme> ColorSchemes => Set<ColorScheme>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Subcategory> Subcategories => Set<Subcategory>();
    public DbSet<PredictionEvent> Events => Set<PredictionEvent>();
    public DbSet<Market> Markets => Set<Market>();
    public DbSet<HourlyMarketJob> HourlyMarketJobs => Set<HourlyMarketJob>();
    public DbSet<ReferenceCandle> ReferenceCandles => Set<ReferenceCandle>();
    public DbSet<EconomicRelease> EconomicReleases => Set<EconomicRelease>();
    public DbSet<EconomicReleaseMarket> EconomicReleaseMarkets => Set<EconomicReleaseMarket>();
    public DbSet<EconomicCalendarSyncState> EconomicCalendarSyncStates => Set<EconomicCalendarSyncState>();
    public DbSet<NaturalEarthquakeCountry> NaturalEarthquakeCountries => Set<NaturalEarthquakeCountry>();
    public DbSet<NaturalWeatherCity> NaturalWeatherCities => Set<NaturalWeatherCity>();
    public DbSet<NaturalEarthquakeObservation> NaturalEarthquakeObservations => Set<NaturalEarthquakeObservation>();
    public DbSet<NaturalEarthquakeIngestion> NaturalEarthquakeIngestions => Set<NaturalEarthquakeIngestion>();
    public DbSet<NaturalEarthquakeOccurrence> NaturalEarthquakeOccurrences => Set<NaturalEarthquakeOccurrence>();
    public DbSet<NaturalEarthquakeMarket> NaturalEarthquakeMarkets => Set<NaturalEarthquakeMarket>();
    public DbSet<NaturalWeatherOccurrence> NaturalWeatherOccurrences => Set<NaturalWeatherOccurrence>();
    public DbSet<NaturalWeatherMarket> NaturalWeatherMarkets => Set<NaturalWeatherMarket>();
    public DbSet<FootballMatch> FootballMatches => Set<FootballMatch>();
    public DbSet<FootballMatchMarket> FootballMatchMarkets => Set<FootballMatchMarket>();
    public DbSet<FootballLeague> FootballLeagues => Set<FootballLeague>();
    public DbSet<FootballOddsQuote> FootballOddsQuotes => Set<FootballOddsQuote>();
    public DbSet<FootballOddsApiRequestLog> FootballOddsApiRequestLogs => Set<FootballOddsApiRequestLog>();
    public DbSet<FootballOddsSyncState> FootballOddsSyncStates => Set<FootballOddsSyncState>();
    public DbSet<FootballOddsMonthlyCreditUsage> FootballOddsMonthlyCreditUsages => Set<FootballOddsMonthlyCreditUsage>();

    public DbSet<ReferenceSubscriptionHealth> ReferenceSubscriptionHealth => Set<ReferenceSubscriptionHealth>();
    public DbSet<QuoteCandle> QuoteCandles => Set<QuoteCandle>();
    public DbSet<QuoteDisplayTick> QuoteDisplayTicks => Set<QuoteDisplayTick>();
    public DbSet<TwelveDataDailyCreditUsage> TwelveDataDailyCreditUsages => Set<TwelveDataDailyCreditUsage>();
    public DbSet<TwelveDataMinuteCreditUsage> TwelveDataMinuteCreditUsages => Set<TwelveDataMinuteCreditUsage>();
    public DbSet<TwelveDataRestObservation> TwelveDataRestObservations => Set<TwelveDataRestObservation>();
    public DbSet<Outcome> Outcomes => Set<Outcome>();
    public DbSet<WalletAccount> WalletAccounts => Set<WalletAccount>();
    public DbSet<LedgerJournal> LedgerJournals => Set<LedgerJournal>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Fill> Fills => Set<Fill>();
    public DbSet<Position> Positions => Set<Position>();
    public DbSet<PositionMovement> PositionMovements => Set<PositionMovement>();
    public DbSet<MarketCollateral> MarketCollaterals => Set<MarketCollateral>();
    public DbSet<MarketMakerConfig> MarketMakerConfigs => Set<MarketMakerConfig>();
    public DbSet<MarketMakerState> MarketMakerStates => Set<MarketMakerState>();
    public DbSet<MarketMakerCapital> MarketMakerCapitals => Set<MarketMakerCapital>();
    public DbSet<MarketMakerCapitalProposal> MarketMakerCapitalProposals => Set<MarketMakerCapitalProposal>();
    public DbSet<MarketResolution> MarketResolutions => Set<MarketResolution>();
    public DbSet<ResolutionPayout> ResolutionPayouts => Set<ResolutionPayout>();
    public DbSet<PlatformSafetyState> PlatformSafetyStates => Set<PlatformSafetyState>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfigurationsFromAssembly(typeof(PredictionMarketDbContext).Assembly);
}
