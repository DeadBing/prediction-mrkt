using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Automation;

/// <summary>
/// Last-price sample persisted only so a reload can redraw the live Forex line. It is not OHLC, strike,
/// recovery, or resolution evidence.
/// </summary>
public sealed class QuoteDisplayTick
{
    private QuoteDisplayTick() { }

    private QuoteDisplayTick(string provider, string symbol, DateTimeOffset at, decimal price)
    {
        Provider = Required(provider, 40).ToLowerInvariant();
        Symbol = Required(symbol, 32).ToUpperInvariant();
        if (at.Offset != TimeSpan.Zero)
            throw new DomainException("Quote display tick must use a UTC timestamp.");
        if (price <= 0)
            throw new DomainException("Quote display tick price must be positive.");
        Id = Guid.NewGuid();
        At = at;
        Price = price;
    }

    public Guid Id { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public string Symbol { get; private set; } = string.Empty;
    public DateTimeOffset At { get; private set; }
    public decimal Price { get; private set; }

    public static QuoteDisplayTick Create(string provider, string symbol, DateTimeOffset at, decimal price) =>
        new(provider, symbol, at, price);

    private static string Required(string value, int maxLength)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is 0 || normalized.Length > maxLength)
            throw new DomainException("Quote display tick identity is invalid.");
        return normalized;
    }
}
