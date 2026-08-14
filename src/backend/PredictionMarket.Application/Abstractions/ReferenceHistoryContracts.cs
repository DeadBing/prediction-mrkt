namespace PredictionMarket.Application.Abstractions;

public sealed record ReferenceHistoryPointDto(
    DateTimeOffset At,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    decimal? Volume);

public sealed record ReferenceTickDto(DateTimeOffset At, decimal Price);

public sealed record ReferenceHistoryDto(
    Guid MarketId,
    string Provider,
    string Symbol,
    string Interval,
    DateTimeOffset AsOf,
    IReadOnlyList<ReferenceHistoryPointDto> Points,
    IReadOnlyList<ReferenceTickDto> Ticks);

public interface IReferenceHistoryQueryService
{
    Task<ReferenceHistoryDto?> GetAsync(
        Guid marketId,
        string interval,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default);
}

public static class ReferenceHistoryPolicy
{
    public const int MaxPoints = 2_000;
    public const int MaxTicks = 3_600;
    public static readonly TimeSpan DisplayTickRetention = TimeSpan.FromHours(26);
    public static readonly IReadOnlyList<string> AllowedIntervals = ["15m", "1h", "4h", "1d", "1mo"];

    public static bool IsAllowedInterval(string value) => AllowedIntervals.Contains(value, StringComparer.Ordinal);

    public static bool IsValidRange(DateTimeOffset from, DateTimeOffset to) =>
        from.Offset == TimeSpan.Zero &&
        to.Offset == TimeSpan.Zero &&
        to > from &&
        to - from <= TimeSpan.FromDays(400);

    public static TimeSpan DisplayTickSampleInterval(TimeSpan range)
    {
        if (range <= TimeSpan.FromHours(2)) return TimeSpan.Zero;
        if (range <= TimeSpan.FromHours(5)) return TimeSpan.FromMinutes(1);
        return TimeSpan.FromMinutes(5);
    }

    public static IReadOnlyList<ReferenceTickDto> SampleTicks(
        IReadOnlyList<ReferenceTickDto> ticks,
        TimeSpan range)
    {
        ArgumentNullException.ThrowIfNull(ticks);
        if (ticks.Count == 0) return [];

        var interval = DisplayTickSampleInterval(range);
        IEnumerable<ReferenceTickDto> sampled = ticks;
        if (interval > TimeSpan.Zero)
        {
            sampled = ticks
                .GroupBy(tick => new DateTimeOffset(tick.At.UtcTicks / interval.Ticks * interval.Ticks, TimeSpan.Zero))
                .Select(group => group.MaxBy(tick => tick.At)!)
                .OrderBy(tick => tick.At);
        }

        var materialized = sampled as IReadOnlyList<ReferenceTickDto> ?? sampled.ToArray();
        return materialized.Count <= MaxTicks
            ? materialized
            : materialized.Skip(materialized.Count - MaxTicks).ToArray();
    }
}
