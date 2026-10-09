using PredictionMarket.Application.Abstractions;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class MarketMakingControlReadModelTests
{
    [Theory]
    [InlineData("2026-10-01T03:59:59+04:00", "2026-09-30T00:00:00Z", "2026-09-01T00:00:00Z")]
    [InlineData("2026-10-01T04:00:00+04:00", "2026-10-01T00:00:00Z", "2026-10-01T00:00:00Z")]
    [InlineData("2026-10-01T04:00:01+04:00", "2026-10-01T00:00:00Z", "2026-10-01T00:00:00Z")]
    public void Period_boundaries_use_utc_instead_of_operator_timezone(string current, string day, string month)
    {
        var now = DateTimeOffset.Parse(current);
        Assert.Equal(DateTimeOffset.Parse(day), MarketMakingControlReadModel.DayStart(now));
        Assert.Equal(DateTimeOffset.Parse(month), MarketMakingControlReadModel.MonthStart(now));
    }

    [Fact]
    public void Missing_category_overrides_inherit_and_larger_overrides_cannot_raise_global_limits()
    {
        var global = new MarketMakingLimits(100, 200, 300, 400, 500, 600, 700, 800);
        Assert.Equal(global, MarketMakingControlReadModel.Effective(global, new()));
        Assert.Equal(global, MarketMakingControlReadModel.Effective(global, new(1_000, 1_000, 1_000, 1_000, 1_000, 1_000, 1_000, 1_000)));
        Assert.Equal(new MarketMakingLimits(0, 100, 200, 300, 400, 500, 600, 700),
            MarketMakingControlReadModel.Effective(global, new(0, 100, 200, 300, 400, 500, 600, 700)));
    }
}
