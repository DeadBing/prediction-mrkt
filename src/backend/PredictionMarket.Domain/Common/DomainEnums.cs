namespace PredictionMarket.Domain.Common;

public enum UserRole { User, Admin }
public enum WalletAccountKind { User, SystemMarketMaker, Treasury, MarketCollateral }
public enum LedgerBucket { Available, Reserved, Collateral }
public enum LedgerJournalType { Genesis, Grant, OrderReserve, OrderRelease, Fill, Split, Merge, Settlement, Adjustment }
public enum MarketTemplate { ManualBinary, PriceDirection, MutuallyExclusive }
public enum MarketStatus { Draft, Scheduled, Open, Suspended, Closing, Closed, Resolving, Settling, Settled, Cancelled }
public enum OrderSide { Buy, Sell }
public enum OrderTimeInForce { GoodTillCancelled, ImmediateOrCancel }
public enum OrderSource { Limit, Quick, MarketMaker }
public enum OrderStatus { Open, PartiallyFilled, Filled, Cancelled, Rejected, Expired }
public enum ResolutionMethod { Manual, CoinbaseCandle, Void }
public enum ResolutionStatus { Proposed, Confirmed }
public enum PositionMovementType { Mint, Trade, Merge, Settlement, Void }
public enum OutboxAudience { System, PublicMarket, PrivateUser }
public enum HourlyMarketJobStatus { Scheduled, Trading, AwaitingCandle, Resolving, Completed }
