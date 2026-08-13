namespace PredictionMarket.Application.Abstractions;

public enum MarketHistoryRange
{
    OneHour,
    OneDay,
    OneWeek,
    OneMonth,
    All
}

public sealed record MarketHistoryPointDto(
    DateTimeOffset At,
    int OpenPriceAtoms,
    int HighPriceAtoms,
    int LowPriceAtoms,
    int ClosePriceAtoms,
    long VolumeAtoms,
    int TradeCount,
    bool IsBaseline);

public sealed record OutcomeMarketHistoryDto(
    Guid OutcomeId,
    int InitialPriceAtoms,
    IReadOnlyList<MarketHistoryPointDto> Points);

public sealed record MarketHistoryDto(
    Guid MarketId,
    string Range,
    int BucketSeconds,
    DateTimeOffset AsOf,
    bool Truncated,
    IReadOnlyList<OutcomeMarketHistoryDto> Outcomes);

public interface IMarketHistoryQueryService
{
    Task<MarketHistoryDto?> GetHistoryAsync(
        Guid marketId,
        MarketHistoryRange range,
        CancellationToken cancellationToken = default);
}

public sealed record MarketHistoryRangeDefinition(
    MarketHistoryRange Value,
    string Name,
    TimeSpan? Duration,
    int BucketSeconds);

public static class MarketHistoryRangePolicy
{
    private static readonly MarketHistoryRangeDefinition[] Definitions =
    [
        new(MarketHistoryRange.OneHour, "1h", TimeSpan.FromHours(1), 60),
        new(MarketHistoryRange.OneDay, "1d", TimeSpan.FromDays(1), 300),
        new(MarketHistoryRange.OneWeek, "1w", TimeSpan.FromDays(7), 3_600),
        new(MarketHistoryRange.OneMonth, "1mo", TimeSpan.FromDays(30), 21_600),
        new(MarketHistoryRange.All, "all", null, 86_400)
    ];

    public static IReadOnlyList<string> AllowedValues { get; } = Definitions.Select(x => x.Name).ToArray();

    public static bool TryParse(string value, out MarketHistoryRange range)
    {
        // Range names are an enum-like path of the query string, not user data. Accepting "1D"
        // alongside "1d" costs nothing and removes a needless client-side trap.
        var definition = Definitions.SingleOrDefault(x => string.Equals(x.Name, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (definition is null)
        {
            range = default;
            return false;
        }

        range = definition.Value;
        return true;
    }

    public static MarketHistoryRangeDefinition Get(MarketHistoryRange range) =>
        Definitions.Single(x => x.Value == range);
}
