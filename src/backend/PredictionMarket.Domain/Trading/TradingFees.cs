using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Trading;

public enum TradingFeeModel { ProbabilityWeighted, ExecutedNotional }

public sealed record TradingFeePolicy(Guid ProfileId, long Revision, TradingFeeModel Model, decimal TakerRate, decimal MakerRate);

public static class TradingFeeCalculator
{
    public const decimal DefaultTakerRate = 0.04m;
    public static void ValidateRate(decimal rate)
    {
        if (rate < 0 || rate > 1 || decimal.Round(rate, 6) != rate)
            throw new DomainException("trading_fee_rate_invalid");
    }

    public static long Calculate(int priceAtoms, long quantity, decimal rate, TradingFeeModel model = TradingFeeModel.ProbabilityWeighted)
    {
        ValidateRate(rate);
        if (priceAtoms < MarketConstants.MinContractPriceAtoms || priceAtoms > MarketConstants.MaxContractPriceAtoms || quantity <= 0)
            throw new DomainException("Invalid fee price or quantity.");
        if (!Enum.IsDefined(model)) throw new DomainException("trading_fee_model_invalid");
        var grossFee = (decimal)quantity * rate * priceAtoms;
        return checked((long)decimal.Ceiling(model == TradingFeeModel.ExecutedNotional ? grossFee :
            grossFee * (MarketConstants.PayoutAtoms - priceAtoms) / MarketConstants.PayoutAtoms));
    }

    // The per-contract ceiling also covers a remainder fragmented into single-contract executions.
    public static long MaximumPerContract(int limitPriceAtoms, decimal takerRate, decimal makerRate,
        TradingFeeModel model = TradingFeeModel.ProbabilityWeighted) =>
        Calculate(model == TradingFeeModel.ExecutedNotional ? limitPriceAtoms : Math.Min(limitPriceAtoms, MarketConstants.PayoutAtoms / 2),
            1, Math.Max(takerRate, makerRate), model);

    public static long MaximumPerContract(Order order, TradingFeeProfile legacyFallback, bool makerOnly = false)
    {
        var policy = order.EffectiveFees(legacyFallback);
        return MaximumPerContract(order.LimitPriceAtoms, makerOnly ? policy.MakerRate : policy.TakerRate, policy.MakerRate, policy.Model);
    }
}

public sealed class TradingFeeProfile
{
    public static readonly Guid DefaultId = Guid.Parse("df66000d-7404-4b4f-a000-000000000001");
    private TradingFeeProfile() { }
    public Guid Id { get; private set; }
    public Guid? CategoryId { get; private set; }
    public Guid? MarketId { get; private set; }
    public TradingFeeModel Model { get; private set; }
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

    // The same preview and locked submission must identify the same immutable market policy.
    // Market scope prevents two concurrent markets from trying to insert the same profile row.
    public static TradingFeeProfile ForExecutedNotional(Guid marketId, long revision, decimal rate, DateTimeOffset? createdAt = null)
    {
        TradingFeeCalculator.ValidateRate(rate);
        if (marketId == Guid.Empty || revision < 0) throw new DomainException("trading_fee_profile_invalid");
        var key = $"premarex:executed-notional:v1:{marketId:D}:{revision.ToString(CultureInfo.InvariantCulture)}:{rate.ToString("0.######", CultureInfo.InvariantCulture)}";
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
        return new() { Id = id, MarketId = marketId, Revision = revision, Model = TradingFeeModel.ExecutedNotional,
            TakerFeeRate = rate, MakerFeeRate = rate, CreatedAt = createdAt ?? DateTimeOffset.UtcNow };
    }

    public TradingFeePolicy ToPolicy() => new(Id, Revision, Model, TakerFeeRate, MakerFeeRate);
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
