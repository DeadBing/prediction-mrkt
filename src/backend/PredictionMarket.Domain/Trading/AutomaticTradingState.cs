using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Trading;

public sealed class AutomaticMarketState
{
    private AutomaticMarketState() { }
    public Guid MarketId { get; private set; }
    public Guid YesOutcomeId { get; private set; }
    public Guid NoOutcomeId { get; private set; }
    public decimal B { get; private set; }
    public int InitialYesPriceBps { get; private set; }
    public long NetYesContracts { get; private set; }
    public long NetNoContracts { get; private set; }
    public string Status { get; private set; } = "Disabled";
    public string? StopReason { get; private set; }
    public long Revision { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public static AutomaticMarketState Create(Guid marketId, Guid yesId, Guid noId, decimal b, int initial, DateTimeOffset now)
    {
        if (marketId == Guid.Empty || yesId == Guid.Empty || noId == Guid.Empty || yesId == noId || b <= 0 || initial is < 100 or > 9900)
            throw new DomainException("automatic_lmsr_parameters_invalid");
        return new() { MarketId = marketId, YesOutcomeId = yesId, NoOutcomeId = noId, B = b,
            InitialYesPriceBps = initial, UpdatedAt = now };
    }
    public void SetStatus(string status, string? reason, DateTimeOffset now)
    {
        if (status is not ("Active" or "Standby" or "RiskLimited" or "Disabled"))
            throw new DomainException("automatic_status_invalid");
        Status = status; StopReason = reason; UpdatedAt = now;
    }
    public void Apply(Guid outcomeId, OrderSide clientSide, long quantity, DateTimeOffset now)
    {
        if (quantity <= 0 || (outcomeId != YesOutcomeId && outcomeId != NoOutcomeId))
            throw new DomainException("automatic_outcome_invalid");
        var change = clientSide == OrderSide.Buy ? quantity : -quantity;
        if (outcomeId == YesOutcomeId) NetYesContracts = checked(NetYesContracts + change);
        else NetNoContracts = checked(NetNoContracts + change);
        Revision = checked(Revision + 1); UpdatedAt = now;
    }
    public void Reconfigure(decimal b, int initial, DateTimeOffset now)
    {
        if (NetYesContracts != 0 || NetNoContracts != 0) throw new DomainException("automatic_lmsr_state_in_use");
        if (b <= 0 || initial is < 100 or > 9900) throw new DomainException("automatic_lmsr_parameters_invalid");
        B = b; InitialYesPriceBps = initial; Revision = checked(Revision + 1); UpdatedAt = now;
    }
}

public sealed class AutomaticExecutionRecord
{
    private AutomaticExecutionRecord() { }
    public Guid Id { get; private set; }
    public Guid MarketId { get; private set; }
    public Guid OrderId { get; private set; }
    public Guid AccountId { get; private set; }
    public Guid? FillId { get; private set; }
    public string LiquiditySource { get; private set; } = "None";
    public Guid OutcomeId { get; private set; }
    public OrderSide Side { get; private set; }
    public long Quantity { get; private set; }
    public int PriceAtoms { get; private set; }
    public long GrossAtoms { get; private set; }
    public long FeeAtoms { get; private set; }
    public int YesPriceBeforeAtoms { get; private set; }
    public int YesPriceAfterAtoms { get; private set; }
    public long RiskBeforeAtoms { get; private set; }
    public long RiskAfterAtoms { get; private set; }
    public string? Reason { get; private set; }
    public string MmStatus { get; private set; } = "Disabled";
    public DateTimeOffset CreatedAt { get; private set; }
    public static AutomaticExecutionRecord Create(Order order, Fill? fill, string source, int before, int after,
        long riskBefore, long riskAfter, string? reason, string status, DateTimeOffset now) => new()
        {
            Id = Guid.NewGuid(), MarketId = order.MarketId, OrderId = order.Id, AccountId = order.AccountId,
            FillId = fill?.Id, LiquiditySource = source, OutcomeId = order.OutcomeId, Side = order.Side,
            Quantity = fill?.Quantity ?? 0, PriceAtoms = fill?.PriceAtoms ?? 0, GrossAtoms = fill?.GrossAtoms ?? 0,
            FeeAtoms = fill is null ? 0 : order.Side == OrderSide.Buy ? fill.BuyerFeeAtoms : fill.SellerFeeAtoms,
            YesPriceBeforeAtoms = before, YesPriceAfterAtoms = after, RiskBeforeAtoms = riskBefore,
            RiskAfterAtoms = riskAfter, Reason = reason, MmStatus = status, CreatedAt = now
        };
}
