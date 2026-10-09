using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Trading;

public static class TradingFeeCalculator
{
    public const decimal DefaultTakerRate = 0.04m;
    public static void ValidateRate(decimal rate)
    {
        if (rate < 0 || rate > 1 || decimal.Round(rate, 6) != rate)
            throw new DomainException("trading_fee_rate_invalid");
    }

    public static long Calculate(int priceAtoms, long quantity, decimal rate)
    {
        ValidateRate(rate);
        if (priceAtoms < MarketConstants.MinContractPriceAtoms || priceAtoms > MarketConstants.MaxContractPriceAtoms || quantity <= 0)
            throw new DomainException("Invalid fee price or quantity.");
        return checked((long)decimal.Ceiling((decimal)quantity * rate * priceAtoms * (MarketConstants.PayoutAtoms - priceAtoms) / MarketConstants.PayoutAtoms));
    }

    // The per-contract ceiling also covers a remainder fragmented into single-contract executions.
    public static long MaximumPerContract(int limitPriceAtoms, decimal takerRate, decimal makerRate) =>
        Calculate(Math.Min(limitPriceAtoms, MarketConstants.PayoutAtoms / 2), 1, Math.Max(takerRate, makerRate));
}

public sealed class TradingFeeProfile
{
    public static readonly Guid DefaultId = Guid.Parse("df66000d-7404-4b4f-a000-000000000001");
    private TradingFeeProfile() { }
    public Guid Id { get; private set; }
    public Guid? CategoryId { get; private set; }
    public long Revision { get; private set; }
    public decimal TakerFeeRate { get; private set; }
    public decimal MakerFeeRate { get; private set; }
    public Guid? ActorId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public static TradingFeeProfile Create(Guid? categoryId, long revision, decimal taker, decimal maker, Guid? actorId, DateTimeOffset now)
    {
        TradingFeeCalculator.ValidateRate(taker); TradingFeeCalculator.ValidateRate(maker);
        return new() { Id = Guid.NewGuid(), CategoryId = categoryId, Revision = revision, TakerFeeRate = taker,
            MakerFeeRate = maker, ActorId = actorId, CreatedAt = now };
    }
    public static TradingFeeProfile Default() => new() { Id = DefaultId, Revision = 0,
        TakerFeeRate = TradingFeeCalculator.DefaultTakerRate, CreatedAt = DateTimeOffset.UnixEpoch };
}

public sealed class TradingFeeSettings
{
    private TradingFeeSettings() { }
    public int Id { get; private set; }
    public long Revision { get; private set; }
    public Guid ProfileId { get; private set; }
    public static TradingFeeSettings Create() => new() { Id = 1, ProfileId = TradingFeeProfile.DefaultId };
    public void Update(Guid profileId, long revision) { ProfileId = profileId; Revision = revision; }
}

public sealed class TradingFeeCategorySettings
{
    private TradingFeeCategorySettings() { }
    public Guid CategoryId { get; private set; }
    public decimal? TakerFeeRate { get; private set; }
    public decimal? MakerFeeRate { get; private set; }
    public Guid ProfileId { get; private set; }
    public static TradingFeeCategorySettings Create(Guid categoryId) => new() { CategoryId = categoryId };
    public void Update(decimal? taker, decimal? maker, Guid profileId)
    {
        if (taker.HasValue) TradingFeeCalculator.ValidateRate(taker.Value);
        if (maker.HasValue) TradingFeeCalculator.ValidateRate(maker.Value);
        TakerFeeRate = taker; MakerFeeRate = maker; ProfileId = profileId;
    }
}
