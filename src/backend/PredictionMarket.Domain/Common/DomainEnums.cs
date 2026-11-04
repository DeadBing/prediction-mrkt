namespace PredictionMarket.Domain.Common;

public enum UserRole { User, Admin }

/// <summary>
/// Serving state of one white-label tenant. <c>Draft</c> is the only state that may exist without a host;
/// <c>Suspended</c> keeps the row and its palettes but stops serving the brand.
/// </summary>
public enum WhiteLabelStatus { Draft, Active, Suspended }

/// <summary>The theme modes a white label can be styled for; mirrors the public site theme cookie.</summary>
public enum ColorSchemeMode { Light, Dark }
public enum WalletAccountKind { User, SystemMarketMaker, Treasury, MarketCollateral, MarketMakerRisk, TradingFeeRevenue }
public enum LedgerBucket { Available, Reserved, Collateral }
public enum LedgerJournalType
{
    Genesis, Grant, OrderReserve, OrderRelease, Fill, Split, Merge, Settlement, Adjustment,
    DisputeBondReserve, DisputeBondRelease, DisputeBondForfeit, ResolutionCompensation, TradingFee
}
public enum MarketTemplate { ManualBinary, PriceDirection, MutuallyExclusive, EconomicRelease, NaturalEarthquake, NaturalWeather, FootballMatch }
public enum MarketStatus { Draft, Scheduled, Open, Suspended, Closing, Closed, Resolving, Settling, Settled, Cancelled }

/// <summary>
/// How the markets of one event relate to each other, and therefore whether the event is browsable as a unit.
/// <para><c>None</c> is a plain container: its markets are surfaced individually, never as an event.</para>
/// <para><c>Independent</c> groups unrelated questions that belong to one topic.</para>
/// <para><c>MutuallyExclusive</c> groups answers where exactly one market resolves yes.</para>
/// </summary>
public enum MarketGrouping { None, Independent, MutuallyExclusive }
public enum OrderSide { Buy, Sell }
public enum OrderTimeInForce { GoodTillCancelled, ImmediateOrCancel, FillOrKill }
public enum OrderSource { Limit, Quick, MarketMaker }
public enum OrderStatus { Open, PartiallyFilled, Filled, Cancelled, Rejected, Expired }
public enum FillKind { Trade, CompleteSetMint }
// CoinbaseCandle remains readable for immutable historical rows; no active provider can create it.
public enum ResolutionMethod
{
    Manual, BinanceSpotKline, TwelveDataTimeSeries, MockKline, Void, CoinbaseCandle, EconomicRelease, MockEconomicRelease,
    UsgsEarthquake, MockUsgsEarthquake, OpenMeteoTemperature, MockOpenMeteoTemperature,
    OddsApiScores, MockOddsApiScores
}
public enum ResolutionStatus { Proposed, Confirmed }
public enum PositionMovementType { Mint, Trade, Merge, Settlement, Void }
public enum OutboxAudience { System, PublicMarket, PrivateUser }
public enum HourlyMarketJobStatus { Scheduled, Trading, AwaitingCandle, Resolving, Completed }
public enum EconomicReleaseCountry { US, EU, JP, GB, CN, CA, AU, CH }
public enum EconomicReleaseEventType { RateDecision, InflationCpiYoY, UnemploymentRate, Other }
public enum EconomicReleaseVariant { Increase, Decrease, Unchanged }
public enum EconomicReleaseDirection { Up, Down, Unchanged }
public enum EconomicReleaseStatus { Discovered, MarketsCreated, AwaitingActual, Stalled, Resolved }

/// <summary>The two questions one earthquake country-month occurrence asks.</summary>
public enum NaturalEarthquakeMarketKind { MaximumMagnitude, EarthquakeCount }

/// <summary>The two questions one weather city-day occurrence asks.</summary>
public enum NaturalWeatherMarketKind { MaximumTemperature, MinimumTemperature }

/// <summary>
/// Lifecycle of one natural occurrence. It always owns its markets, so there is no discovery-only state:
/// the occurrence row and its markets are written in the same transaction.
/// </summary>
public enum NaturalOccurrenceStatus { MarketsCreated, AwaitingObservation, Stalled, Resolved }

/// <summary>
/// Where a published earthquake threshold came from. Anything other than <c>History</c> means the provider was
/// unavailable when the month opened, and the market says so in its published rules.
/// </summary>
public enum NaturalThresholdSource { History, LastKnownGood, Default }

/// <summary>Where a published initial probability came from. <c>Fallback</c> is never a successful reading.</summary>
public enum NaturalProbabilitySource { Ensemble, Fallback }

/// <summary>
/// Why a weather occurrence fell back to an even split. A stable code so an operator surface can localise it; the
/// human-readable detail is stored alongside it.
/// </summary>
public enum NaturalFallbackReason { None, EnsembleUnavailable, EnsembleInsufficientMembers }

/// <summary>The three mutually exclusive answers one football match-winner group asks.</summary>
public enum FootballMatchWinner { Home, Draw, Away }

/// <summary>
/// Lifecycle of one football match occurrence. <c>Discovered</c> is stored without markets; every later status
/// requires the published Home/Draw/Away group.
/// </summary>
public enum FootballMatchStatus { Discovered, MarketsCreated, AwaitingScore, Stalled, Resolved }

/// <summary>Where a published initial probability came from. Odds never rewrite a published market.</summary>
public enum FootballProbabilitySource { ConsensusOdds, Fallback }
