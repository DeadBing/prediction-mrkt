namespace PredictionMarket.Domain.Common;

public enum UserRole { User, Admin }
public enum WalletAccountKind { User, SystemMarketMaker, Treasury, MarketCollateral }
public enum LedgerBucket { Available, Reserved, Collateral }
public enum LedgerJournalType
{
    Genesis, Grant, OrderReserve, OrderRelease, Fill, Split, Merge, Settlement, Adjustment,
    DisputeBondReserve, DisputeBondRelease, DisputeBondForfeit, ResolutionCompensation
}
public enum MarketTemplate { ManualBinary, PriceDirection, MutuallyExclusive, EconomicRelease }
public enum MarketStatus { Draft, Scheduled, Open, Suspended, Closing, Closed, Resolving, Settling, Settled, Cancelled }

/// <summary>
/// How the markets of one event relate to each other, and therefore whether the event is browsable as a unit.
/// <para><c>None</c> is a plain container: its markets are surfaced individually, never as an event.</para>
/// <para><c>Independent</c> groups unrelated questions that belong to one topic.</para>
/// <para><c>MutuallyExclusive</c> groups answers where exactly one market resolves yes.</para>
/// </summary>
public enum MarketGrouping { None, Independent, MutuallyExclusive }
public enum OrderSide { Buy, Sell }
public enum OrderTimeInForce { GoodTillCancelled, ImmediateOrCancel }
public enum OrderSource { Limit, Quick, MarketMaker }
public enum OrderStatus { Open, PartiallyFilled, Filled, Cancelled, Rejected, Expired }
public enum FillKind { Trade, CompleteSetMint }
// CoinbaseCandle remains readable for immutable historical rows; no active provider can create it.
public enum ResolutionMethod { Manual, BinanceSpotKline, TwelveDataTimeSeries, MockKline, Void, CoinbaseCandle, EconomicRelease, MockEconomicRelease }
public enum ResolutionStatus { Proposed, Confirmed }
public enum PositionMovementType { Mint, Trade, Merge, Settlement, Void }
public enum OutboxAudience { System, PublicMarket, PrivateUser }
public enum HourlyMarketJobStatus { Scheduled, Trading, AwaitingCandle, Resolving, Completed }
public enum EconomicReleaseCountry { US, EU, JP, GB, CN, CA, AU, CH }
public enum EconomicReleaseEventType { RateDecision, InflationCpiYoY, UnemploymentRate, Other }
public enum EconomicReleaseVariant { Increase, Decrease, Unchanged }
public enum EconomicReleaseDirection { Up, Down, Unchanged }
public enum EconomicReleaseStatus { Discovered, MarketsCreated, AwaitingActual, Stalled, Resolved }
