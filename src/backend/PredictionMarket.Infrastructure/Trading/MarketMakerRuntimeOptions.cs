using Microsoft.Extensions.Configuration;

namespace PredictionMarket.Infrastructure.Trading;

public sealed record MarketMakerRuntimeOptions(bool Enabled, int RefreshSeconds, int MaxMarketsPerCycle)
{
    public static MarketMakerRuntimeOptions Read(IConfiguration configuration) => new(
        configuration.GetValue("MarketMaker:Enabled", false),
        Math.Clamp(configuration.GetValue("MarketMaker:RefreshSeconds", 5), 1, 300),
        Math.Clamp(configuration.GetValue("MarketMaker:MaxMarketsPerCycle", 100), 1, 100));
}
