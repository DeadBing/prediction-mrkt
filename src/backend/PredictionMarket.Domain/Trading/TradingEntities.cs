using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Trading;

public sealed class Order
{
    private Order() { }
    private Order(Guid id, Guid accountId, Guid marketId, Guid outcomeId, OrderSide side, OrderTimeInForce timeInForce,
        OrderSource source, int limitPriceAtoms, long quantity, Guid clientOrderId, long bookSequence, DateTimeOffset now)
    {
        _ = MarketConstants.Notional(limitPriceAtoms, quantity);
        Id = id; AccountId = accountId; MarketId = marketId; OutcomeId = outcomeId; Side = side; TimeInForce = timeInForce;
        Source = source; LimitPriceAtoms = limitPriceAtoms; Quantity = quantity; ClientOrderId = clientOrderId;
        BookSequence = bookSequence; Status = OrderStatus.Open; CreatedAt = now; UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid AccountId { get; private set; }
    public Guid MarketId { get; private set; }
    public Guid OutcomeId { get; private set; }
    public OrderSide Side { get; private set; }
    public OrderTimeInForce TimeInForce { get; private set; }
    public OrderSource Source { get; private set; }
    public int LimitPriceAtoms { get; private set; }
    public long Quantity { get; private set; }
    public long FilledQuantity { get; private set; }
    public Guid ClientOrderId { get; private set; }
    public long BookSequence { get; private set; }
    public OrderStatus Status { get; private set; }
    // Set once at the end of the placing command. Older writers leave it null.
    public OrderStatus? PlacementStatus { get; private set; }
    public bool SelfTradePrevented { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    // Null belongs to legacy writers, whose BUY holds contain only the remaining limit notional.
    public long? ReservedAtoms { get; private set; }
    public Guid? FeeProfileId { get; private set; }
    public long? FeeProfileRevision { get; private set; }
    public TradingFeeModel? FeeModel { get; private set; }
    public decimal? SnapshotTakerFeeRate { get; private set; }
    public decimal? SnapshotMakerFeeRate { get; private set; }
    public void SnapshotFees(TradingFeeProfile profile)
    {
        if (FeeProfileId.HasValue) throw new DomainException("Order fee policy is immutable.");
        FeeProfileId = profile.Id; FeeProfileRevision = profile.Revision; FeeModel = profile.Model;
        SnapshotTakerFeeRate = profile.TakerFeeRate; SnapshotMakerFeeRate = profile.MakerFeeRate;
    }
    public TradingFeePolicy EffectiveFees(TradingFeeProfile legacyFallback)
    {
        var policy = FeeProfileId.HasValue
            ? new TradingFeePolicy(FeeProfileId.Value, FeeProfileRevision!.Value, FeeModel!.Value,
                SnapshotTakerFeeRate!.Value, SnapshotMakerFeeRate!.Value)
            : legacyFallback.ToPolicy();
        // The Smart MM wallet and the fee revenue wallet belong to the same company.
        // Only the participant side pays the simple fee; Classic MM retains its original policy.
        return Source == OrderSource.MarketMaker && policy.Model == TradingFeeModel.ExecutedNotional
            ? policy with { TakerRate = 0, MakerRate = 0 } : policy;
    }
    public void SetReservedAtoms(long atoms)
    {
        if (atoms < 0 || Side != OrderSide.Buy) throw new DomainException("Invalid order reservation.");
        ReservedAtoms = atoms;
    }
    public long RemainingQuantity => Quantity - FilledQuantity;
    public bool IsOpen => Status is OrderStatus.Open or OrderStatus.PartiallyFilled;
    public void RecordPlacementStatus()
    {
        if (PlacementStatus.HasValue) throw new DomainException("Order placement status is immutable.");
        PlacementStatus = Status;
    }
    // Detached economic simulation for atomic FOK planning; identities and immutable terms are preserved.
    public Order CopyForMatching() => (Order)MemberwiseClone();

    public static Order Create(Guid accountId, Guid marketId, Guid outcomeId, OrderSide side, OrderTimeInForce timeInForce,
        OrderSource source, int limitPriceAtoms, long quantity, Guid clientOrderId, long bookSequence, DateTimeOffset now) =>
        new(Guid.NewGuid(), accountId, marketId, outcomeId, side, timeInForce, source, limitPriceAtoms, quantity, clientOrderId, bookSequence, now);

    public bool Crosses(Order resting)
    {
        if (!IsOpen || !resting.IsOpen || MarketId != resting.MarketId || OutcomeId != resting.OutcomeId || Side == resting.Side) return false;
        return Side == OrderSide.Buy ? LimitPriceAtoms >= resting.LimitPriceAtoms : LimitPriceAtoms <= resting.LimitPriceAtoms;
    }

    public void ApplyFill(long quantity, DateTimeOffset now)
    {
        if (!IsOpen || quantity <= 0 || quantity > RemainingQuantity) throw new DomainException("Invalid fill quantity.");
        FilledQuantity = checked(FilledQuantity + quantity);
        Status = FilledQuantity == Quantity ? OrderStatus.Filled : OrderStatus.PartiallyFilled;
        UpdatedAt = now;
        if (Status == OrderStatus.Filled) ClosedAt = now;
    }

    public void Cancel(DateTimeOffset now)
    {
        if (!IsOpen) return;
        Status = OrderStatus.Cancelled; UpdatedAt = now; ClosedAt = now;
    }

    public void Expire(DateTimeOffset now)
    {
        if (!IsOpen) return;
        Status = OrderStatus.Expired; UpdatedAt = now; ClosedAt = now;
    }

    public void PreventSelfTrade(DateTimeOffset now)
    {
        if (!IsOpen) throw new DomainException("Only an open order can be stopped for self-trade prevention.");
        SelfTradePrevented = true;
        Cancel(now);
    }
}

public sealed class Fill
{
    private Fill() { }
    private Fill(Guid marketId, Guid outcomeId, Guid buyOrderId, Guid? sellOrderId, Guid makerOrderId, Guid takerOrderId,
        Guid buyerAccountId, Guid? sellerAccountId, FillKind kind, Guid executionGroupId, int priceAtoms, long quantity,
        long matchSequence, int executionIndex, DateTimeOffset now)
    {
        if (executionGroupId == Guid.Empty || matchSequence <= 0 || executionIndex < 0) throw new DomainException("Invalid fill execution sequence.");
        if ((kind == FillKind.Trade && (!sellOrderId.HasValue || !sellerAccountId.HasValue)) ||
            (kind == FillKind.CompleteSetMint && (sellOrderId.HasValue || sellerAccountId.HasValue)))
            throw new DomainException("Fill counterpart fields do not match the fill kind.");
        Id = Guid.NewGuid(); MarketId = marketId; OutcomeId = outcomeId; BuyOrderId = buyOrderId; SellOrderId = sellOrderId;
        MakerOrderId = makerOrderId; TakerOrderId = takerOrderId; BuyerAccountId = buyerAccountId; SellerAccountId = sellerAccountId;
        Kind = kind; ExecutionGroupId = executionGroupId; PriceAtoms = priceAtoms; Quantity = quantity; GrossAtoms = MarketConstants.Notional(priceAtoms, quantity);
        MatchSequence = matchSequence; ExecutionIndex = executionIndex; CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid MarketId { get; private set; }
    public Guid OutcomeId { get; private set; }
    public Guid BuyOrderId { get; private set; }
    public Guid? SellOrderId { get; private set; }
    public Guid MakerOrderId { get; private set; }
    public Guid TakerOrderId { get; private set; }
    public Guid BuyerAccountId { get; private set; }
    public Guid? SellerAccountId { get; private set; }
    public FillKind Kind { get; private set; }
    public Guid ExecutionGroupId { get; private set; }
    public int PriceAtoms { get; private set; }
    public long Quantity { get; private set; }
    public long GrossAtoms { get; private set; }
    public long MatchSequence { get; private set; }
    public int ExecutionIndex { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? FeeProfileId { get; private set; }
    public long FeeProfileRevision { get; private set; }
    public decimal MakerFeeRate { get; private set; }
    public decimal TakerFeeRate { get; private set; }
    public long BuyerFeeAtoms { get; private set; }
    public long SellerFeeAtoms { get; private set; }
    public Guid? BuyerFeeProfileId { get; private set; }
    public long? BuyerFeeProfileRevision { get; private set; }
    public TradingFeeModel? BuyerFeeModel { get; private set; }
    public decimal? BuyerAppliedFeeRate { get; private set; }
    public Guid? SellerFeeProfileId { get; private set; }
    public long? SellerFeeProfileRevision { get; private set; }
    public TradingFeeModel? SellerFeeModel { get; private set; }
    public decimal? SellerAppliedFeeRate { get; private set; }
    public void ApplyFees(TradingFeeProfile profile)
    {
        ApplyPolicies(profile.ToPolicy(), profile.ToPolicy());
    }
    public void ApplyFees(TradingFeeProfile legacyFallback, Order maker, Order taker)
    {
        if (maker.Id != MakerOrderId || taker.Id != TakerOrderId)
            throw new DomainException("Fill fee orders do not match.");
        ApplyPolicies(maker.EffectiveFees(legacyFallback), taker.EffectiveFees(legacyFallback));
    }
    private void ApplyPolicies(TradingFeePolicy maker, TradingFeePolicy taker)
    {
        if (FeeProfileId.HasValue) throw new DomainException("Fill fees are immutable.");
        var buyer = BuyOrderId == MakerOrderId ? maker : taker;
        var seller = SellOrderId == MakerOrderId ? maker : taker;
        // Preserve the original fields for old consumers; side-specific fields are authoritative.
        FeeProfileId = taker.ProfileId; FeeProfileRevision = taker.Revision;
        MakerFeeRate = maker.MakerRate; TakerFeeRate = taker.TakerRate;
        BuyerFeeProfileId = buyer.ProfileId; BuyerFeeProfileRevision = buyer.Revision; BuyerFeeModel = buyer.Model;
        BuyerAppliedFeeRate = BuyOrderId == MakerOrderId ? buyer.MakerRate : buyer.TakerRate;
        BuyerFeeAtoms = TradingFeeCalculator.Calculate(PriceAtoms, Quantity, BuyerAppliedFeeRate.Value, buyer.Model);
        if (SellOrderId.HasValue)
        {
            SellerFeeProfileId = seller.ProfileId; SellerFeeProfileRevision = seller.Revision; SellerFeeModel = seller.Model;
            SellerAppliedFeeRate = SellOrderId == MakerOrderId ? seller.MakerRate : seller.TakerRate;
            SellerFeeAtoms = TradingFeeCalculator.Calculate(PriceAtoms, Quantity, SellerAppliedFeeRate.Value, seller.Model);
        }
    }

    public static Fill Create(Order maker, Order taker, long quantity, DateTimeOffset now, int executionIndex = 0)
    {
        var buy = maker.Side == OrderSide.Buy ? maker : taker;
        var sell = maker.Side == OrderSide.Sell ? maker : taker;
        return new(maker.MarketId, maker.OutcomeId, buy.Id, sell.Id, maker.Id, taker.Id, buy.AccountId, sell.AccountId,
            FillKind.Trade, Guid.NewGuid(), maker.LimitPriceAtoms, quantity, taker.BookSequence, executionIndex, now);
    }

    public static Fill CreateCompleteSet(
        Order maker,
        Order taker,
        Order filledBuyOrder,
        int priceAtoms,
        long quantity,
        DateTimeOffset now,
        int executionIndex,
        Guid executionGroupId)
    {
        if (maker.Side != OrderSide.Buy || taker.Side != OrderSide.Buy ||
            maker.MarketId != taker.MarketId || maker.OutcomeId == taker.OutcomeId ||
            (filledBuyOrder.Id != maker.Id && filledBuyOrder.Id != taker.Id))
            throw new DomainException("Invalid complete-set fill orders.");

        return new(maker.MarketId, filledBuyOrder.OutcomeId, filledBuyOrder.Id, null, maker.Id, taker.Id,
            filledBuyOrder.AccountId, null, FillKind.CompleteSetMint, executionGroupId, priceAtoms, quantity,
            taker.BookSequence, executionIndex, now);
    }
}

public sealed class Position
{
    private Position() { }
    private Position(Guid accountId, Guid outcomeId) { Id = Guid.NewGuid(); AccountId = accountId; OutcomeId = outcomeId; }

    public Guid Id { get; private set; }
    public Guid AccountId { get; private set; }
    public Guid OutcomeId { get; private set; }
    public long Quantity { get; private set; }
    public long ReservedQuantity { get; private set; }
    public long CostBasisAtoms { get; private set; }
    public long RealizedPnlAtoms { get; private set; }
    public long FreeQuantity => Quantity - ReservedQuantity;
    public static Position Create(Guid accountId, Guid outcomeId) => new(accountId, outcomeId);

    public void Acquire(long quantity, long costAtoms)
    {
        if (quantity <= 0 || costAtoms < 0) throw new DomainException("Invalid position acquisition.");
        Quantity = checked(Quantity + quantity); CostBasisAtoms = checked(CostBasisAtoms + costAtoms);
    }

    public void Mint(long quantity) => Acquire(quantity, 0);

    public void Burn(long quantity)
    {
        if (quantity <= 0 || ReservedQuantity != 0 || Quantity < quantity) throw new DomainException("Position cannot be burned.");
        Quantity -= quantity;
        if (Quantity == 0) CostBasisAtoms = 0;
    }

    public void Reserve(long quantity)
    {
        if (quantity <= 0 || FreeQuantity < quantity) throw new DomainException("Insufficient free outcome tokens.");
        ReservedQuantity = checked(ReservedQuantity + quantity);
    }

    public long SettleSale(long quantity, long proceedsAtoms)
    {
        if (quantity <= 0 || ReservedQuantity < quantity || Quantity < quantity) throw new DomainException("Reserved position is insufficient.");
        var releasedBasis = quantity == Quantity ? CostBasisAtoms : checked((long)((decimal)CostBasisAtoms * quantity / Quantity));
        Quantity -= quantity; ReservedQuantity -= quantity; CostBasisAtoms -= releasedBasis;
        RealizedPnlAtoms = checked(RealizedPnlAtoms + proceedsAtoms - releasedBasis);
        return releasedBasis;
    }

    public void Release(long quantity)
    {
        if (quantity <= 0 || ReservedQuantity < quantity) throw new DomainException("Reserved position is insufficient.");
        ReservedQuantity -= quantity;
    }

    public PositionSettlement Settle(long payoutAtoms)
    {
        if (payoutAtoms < 0) throw new DomainException("Settlement payout cannot be negative.");
        if (ReservedQuantity != 0) throw new DomainException("Reserved outcome tokens must be released before settlement.");
        var result = new PositionSettlement(Quantity, CostBasisAtoms, payoutAtoms, payoutAtoms - CostBasisAtoms);
        Quantity = 0;
        CostBasisAtoms = 0;
        RealizedPnlAtoms = checked(RealizedPnlAtoms + result.RealizedPnlAtoms);
        return result;
    }
}

public sealed record PositionSettlement(long Quantity, long CostBasisAtoms, long PayoutAtoms, long RealizedPnlAtoms);

public sealed class MarketCollateral
{
    private MarketCollateral() { }
    private MarketCollateral(Guid marketId, Guid accountId) { Id = Guid.NewGuid(); MarketId = marketId; AccountId = accountId; }
    public Guid Id { get; private set; }
    public Guid MarketId { get; private set; }
    public Guid AccountId { get; private set; }
    public long OutstandingSets { get; private set; }
    public long LockedAtoms { get; private set; }
    public static MarketCollateral Create(Guid marketId, Guid accountId) => new(marketId, accountId);
    public void Split(long quantity)
    {
        if (quantity <= 0) throw new DomainException("Split quantity must be positive.");
        OutstandingSets = checked(OutstandingSets + quantity); LockedAtoms = checked(LockedAtoms + MarketConstants.PayoutAtoms * quantity);
    }
    public void Merge(long quantity)
    {
        if (quantity <= 0 || OutstandingSets < quantity) throw new DomainException("Outstanding complete sets are insufficient.");
        OutstandingSets -= quantity; LockedAtoms -= checked(MarketConstants.PayoutAtoms * quantity);
    }

    public long ReleaseForSettlement()
    {
        var amount = LockedAtoms;
        OutstandingSets = 0;
        LockedAtoms = 0;
        return amount;
    }
}

public sealed class PositionMovement
{
    private PositionMovement() { }
    private PositionMovement(Guid outcomeId, Guid? fromAccountId, Guid? toAccountId, PositionMovementType type, long quantity, string reference, DateTimeOffset now)
    { Id = Guid.NewGuid(); OutcomeId = outcomeId; FromAccountId = fromAccountId; ToAccountId = toAccountId; Type = type; Quantity = quantity; Reference = reference; CreatedAt = now; }
    public Guid Id { get; private set; }
    public Guid OutcomeId { get; private set; }
    public Guid? FromAccountId { get; private set; }
    public Guid? ToAccountId { get; private set; }
    public PositionMovementType Type { get; private set; }
    public long Quantity { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    // Null identifies history written before period P/L reporting was introduced.
    public long? RealizedPnlAtoms { get; private set; }
    public static PositionMovement Create(Guid outcomeId, Guid? from, Guid? to, PositionMovementType type, long quantity, string reference, DateTimeOffset now, long realizedPnlAtoms = 0)
    {
        if (quantity <= 0 || from == to || (from is null && to is null)) throw new DomainException("Invalid position movement.");
        return new(outcomeId, from, to, type, quantity, reference, now) { RealizedPnlAtoms = realizedPnlAtoms };
    }
}
