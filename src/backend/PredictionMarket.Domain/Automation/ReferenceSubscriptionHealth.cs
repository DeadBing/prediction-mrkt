using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Automation;

/// <summary>Stable provider identities for the reference-quote subscription mirror.</summary>
public static class ReferenceSubscriptionProviders
{
    public const string TwelveData = "twelvedata";
}

/// <summary>
/// The last known state of the reference-quote streaming subscription, written by the Worker and read by admin.
/// The subscription itself lives in Worker memory, so it is mirrored here to stay visible to operators: a provider
/// that cannot stream a symbol degrades that symbol to REST instead of stopping the platform, and that degradation
/// must not be silent.
/// </summary>
public sealed class ReferenceSubscriptionHealth
{
    public const int MaximumSymbolsLength = 256;
    public const int MaximumReasonLength = 400;

    private ReferenceSubscriptionHealth() { }

    private ReferenceSubscriptionHealth(string provider, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7();
        Provider = NormalizeProvider(provider);
        UpdatedAt = now.ToUniversalTime();
    }

    public Guid Id { get; private set; }

    public string Provider { get; private set; } = string.Empty;

    public bool Connected { get; private set; }

    /// <summary>Symbols the provider acknowledged as streaming, comma separated in a stable order.</summary>
    public string? ActiveSymbols { get; private set; }

    /// <summary>Symbols the provider refused or omitted, which therefore rely on REST.</summary>
    public string? FallbackSymbols { get; private set; }

    public DateTimeOffset? LastAcknowledgedAt { get; private set; }

    public DateTimeOffset? LastFailureAt { get; private set; }

    public string? LastFailureReason { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static ReferenceSubscriptionHealth Create(string provider, DateTimeOffset now) => new(provider, now);

    public void RecordAcknowledgement(
        IEnumerable<string> activeSymbols,
        IEnumerable<string> fallbackSymbols,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(activeSymbols);
        ArgumentNullException.ThrowIfNull(fallbackSymbols);
        var utc = now.ToUniversalTime();
        Connected = true;
        ActiveSymbols = JoinSymbols(activeSymbols);
        FallbackSymbols = JoinSymbols(fallbackSymbols);
        LastAcknowledgedAt = utc;
        if (FallbackSymbols is null)
        {
            LastFailureAt = null;
            LastFailureReason = null;
        }

        UpdatedAt = utc;
    }

    public void RecordDisconnected(string? reason, DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        Connected = false;
        // Every symbol relies on REST while there is no session, so the previous active set must not linger.
        FallbackSymbols = JoinSymbols(SplitSymbols(ActiveSymbols).Concat(SplitSymbols(FallbackSymbols)));
        ActiveSymbols = null;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            LastFailureAt = utc;
            LastFailureReason = Trim(reason, MaximumReasonLength);
        }

        UpdatedAt = utc;
    }

    public IReadOnlyList<string> ReadActiveSymbols() => SplitSymbols(ActiveSymbols);

    public IReadOnlyList<string> ReadFallbackSymbols() => SplitSymbols(FallbackSymbols);

    private static string? JoinSymbols(IEnumerable<string> symbols)
    {
        var ordered = symbols
            .Where(symbol => !string.IsNullOrWhiteSpace(symbol))
            .Select(symbol => symbol.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(symbol => symbol, StringComparer.Ordinal)
            .ToArray();
        if (ordered.Length == 0) return null;
        var joined = string.Join(',', ordered);
        if (joined.Length > MaximumSymbolsLength)
            throw new DomainException("Reference subscription symbol list is too long.");
        return joined;
    }

    private static IReadOnlyList<string> SplitSymbols(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string NormalizeProvider(string value)
    {
        var provider = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (provider.Length == 0 || provider.Length > 40)
            throw new DomainException("Reference subscription provider is invalid.");
        return provider;
    }

    private static string Trim(string value, int maximum) =>
        value.Length <= maximum ? value : value[..maximum];
}
