namespace PredictionMarket.Application.Abstractions;

public sealed record ReferenceHistoryPointDto(
    DateTimeOffset At,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    decimal? Volume);

public sealed record ReferenceHistoryDto(
    Guid MarketId,
    string Provider,
    string Symbol,
    string Interval,
    DateTimeOffset AsOf,
    IReadOnlyList<ReferenceHistoryPointDto> Points);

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
    public static readonly IReadOnlyList<string> AllowedIntervals = ["15m", "1h", "4h", "1d", "1mo"];

    public static bool IsAllowedInterval(string value) => AllowedIntervals.Contains(value, StringComparer.Ordinal);

    public static bool IsValidRange(DateTimeOffset from, DateTimeOffset to) =>
        from.Offset == TimeSpan.Zero &&
        to.Offset == TimeSpan.Zero &&
        to > from &&
        to - from <= TimeSpan.FromDays(400);
}
